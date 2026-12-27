using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CareFlow.Tests.Web;

public sealed class WebApiAndRbacIntegrationTests : IDisposable
{
    private readonly string _dbPath;
    private readonly WebApplicationFactory<Program> _factory;

    public WebApiAndRbacIntegrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"careflow-web-{Guid.NewGuid():N}.db");
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureServices(services => services.AddDataProtection().UseEphemeralDataProtectionProvider());
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["CareFlow:DatabaseProvider"] = "Sqlite",
                        ["CareFlow:SqlitePath"] = _dbPath,
                        ["CareFlow:SeedInitialData"] = "true",
                        ["CareFlow:SeedMode"] = "FullSample"
                    });
                });
            });
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public async Task RestApi_OpenApi_And_SignalRNegotiate_WorkEndToEnd()
    {
        // Unauthenticated non-HTML endpoints must return clean 401 Unauthorized (with NO Location header)
        var unauthClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var path in new[]
        {
            "/api/v1/time",
            "/api/v1/schedule/specialties",
            "/api/v1/schedule/doctors",
            "/api/v1/schedule/slots?specialtyId=1&preferredTime=09:00",
            "/api/v1/lookup?bookingCode=CF-1&phoneLast4=0000",
            "/api/v1/queue/board",
            "/api/v1/bookings/mine",
            "/api/v1/notifications",
            "/api/v1/search/quick?q=admin",
            "/openapi/v1.json",
            "/api/docs"
        })
        {
            var resp = await unauthClient.GetAsync(path);
            AssertUnauthorizedApi(resp, path);
        }

        var unauthNeg = await unauthClient.PostAsync("/hubs/schedule/negotiate?negotiateVersion=1", new StringContent(""));
        AssertUnauthorizedApi(unauthNeg, "POST /hubs/schedule/negotiate?negotiateVersion=1");

        // Authenticated client (patient01) accesses REST API, OpenAPI, Swagger/Docs, SignalR, and portal pages cleanly
        var authClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(authClient, "patient01", DatabaseSeeder.DefaultPassword);

        var timeResp = await authClient.GetAsync("/api/v1/time");
        Assert.Equal(HttpStatusCode.OK, timeResp.StatusCode);
        Assert.Contains("UTC+7", await timeResp.Content.ReadAsStringAsync());

        var slotsResp = await authClient.GetAsync("/api/v1/schedule/slots?specialtyId=1&preferredTime=09:00");
        Assert.Equal(HttpStatusCode.OK, slotsResp.StatusCode);
        var slotsJson = await slotsResp.Content.ReadAsStringAsync();
        Assert.Contains("generatedAtVietnam", slotsJson);
        Assert.Contains("dayStrip", slotsJson);

        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/api/v1/schedule/slots?specialtyId=1&preferredTime=09:00&mode=LeastBusy")).StatusCode);

        var openApi = await authClient.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        Assert.Contains("CareFlow Intelligent Scheduling API", await openApi.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/api/docs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/swagger")).StatusCode);

        var neg = await authClient.PostAsync("/hubs/schedule/negotiate?negotiateVersion=1", new StringContent(""));
        Assert.Equal(HttpStatusCode.OK, neg.StatusCode);
        Assert.Contains("connectionToken", await neg.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/Doctors")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/Lookup")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/QueueBoard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await authClient.GetAsync("/api/v1/queue/board")).StatusCode);
    }

    [Fact]
    public async Task Rbac_EnforcesStrictRoleIsolation_AcrossWebAndApi()
    {
        // Patient
        var patientClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(patientClient, "patient01", DatabaseSeeder.DefaultPassword);

        Assert.Equal(HttpStatusCode.OK, (await patientClient.GetAsync("/Appointments")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await patientClient.GetAsync("/Appointments/Waitlist")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await patientClient.GetAsync("/Account/Family")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await patientClient.GetAsync("/api/v1/bookings/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await patientClient.GetAsync("/api/v1/notifications")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await patientClient.GetAsync("/api/v1/analytics/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await patientClient.GetAsync("/api/v1/admin/patients/1/summary")).StatusCode);
        Assert.Contains("/Account/AccessDenied", (await patientClient.GetAsync("/Admin/Dashboard")).Headers.Location?.PathAndQuery ?? "");
        Assert.Contains("/Account/AccessDenied", (await patientClient.GetAsync("/Staff/CheckIn")).Headers.Location?.PathAndQuery ?? "");

        // Doctor
        var doctorClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(doctorClient, "doctor01", DatabaseSeeder.DefaultPassword);
        Assert.Equal(HttpStatusCode.OK, (await doctorClient.GetAsync("/Doctor/Schedule")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await doctorClient.GetAsync("/Doctor/Shifts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await doctorClient.GetAsync("/Staff/CheckIn")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await doctorClient.GetAsync("/api/v1/search/quick?q=CF")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await doctorClient.GetAsync("/api/v1/audit/recent")).StatusCode);
        Assert.Contains("/Account/AccessDenied", (await doctorClient.GetAsync("/Admin/SystemTools")).Headers.Location?.PathAndQuery ?? "");

        // Admin
        var adminClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(adminClient, "admin", DatabaseSeeder.DefaultPassword);

        foreach (var path in new[]
        {
            "/Admin/Dashboard", "/Admin/Appointments", "/Admin/Specialties",
            "/Admin/Doctors", "/Admin/Patients", "/Admin/Shifts", "/Admin/Users", "/Admin/AuditLogs",
            "/Admin/Outbox", "/Admin/SystemTools", "/Staff/CheckIn", "/QueueBoard",
            "/api/v1/analytics/dashboard", "/api/v1/audit/recent", "/api/v1/notifications",
            "/api/v1/search/quick?q=CF", "/api/v1/admin/patients/1/summary", "/api/v1/queue/board",
            "/Appointments/Ticket/1", "/Appointments/Ics/1"
        })
        {
            var r = await adminClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }

        var csv = await adminClient.GetAsync("/Admin/ExportCsv");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Contains("DatLucUTC7,CapNhatLucUTC7", await csv.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Rbac_Receptionist_AllowedFrontDeskPages_AndDeniedAdminOnlyRoutesAndApi()
    {
        var receptionClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(receptionClient, "reception01", DatabaseSeeder.DefaultPassword);

        foreach (var allowedPath in new[]
        {
            "/Staff/CheckIn",
            "/Admin/Appointments",
            "/Admin/Patients",
            "/api/v1/admin/patients/1/summary",
            "/",
            "/QueueBoard"
        })
        {
            var resp = await receptionClient.GetAsync(allowedPath);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        foreach (var deniedAdminPath in new[]
        {
            "/Admin/Dashboard",
            "/Admin/Specialties",
            "/Admin/Doctors",
            "/Admin/Shifts",
            "/Admin/Users",
            "/Admin/SystemTools",
            "/Admin/AuditLogs"
        })
        {
            var resp = await receptionClient.GetAsync(deniedAdminPath);
            bool isDenied = resp.StatusCode == HttpStatusCode.Forbidden
                || (resp.StatusCode == HttpStatusCode.Redirect
                    && (resp.Headers.Location?.OriginalString ?? "").Contains("/Account/AccessDenied", StringComparison.OrdinalIgnoreCase));
            Assert.True(isDenied, $"Receptionist must be denied on {deniedAdminPath}, but received {(int)resp.StatusCode} ({resp.Headers.Location}).");
        }

        var analyticsResp = await receptionClient.GetAsync("/api/v1/analytics/dashboard");
        Assert.Equal(HttpStatusCode.Forbidden, analyticsResp.StatusCode);
    }

    [Fact]
    public async Task ClinicalSummaryPage_AllowsOwnerCompletedVisit_RedirectsNonCompleted_AndBlocksOtherPatient()
    {
        int completedVisitId;
        int nonCompletedVisitId;
        DateOnly followUpDate;
        int expectedSpecialtyId;
        int expectedDoctorId;
        const string expectedDiagnosis = "Viêm xoang mạn tính ổn định";
        const string expectedAdvice = "Rửa mũi bằng nước muối sinh lý 2 lần mỗi ngày";

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CareFlowDbContext>();
            var bookingUc = scope.ServiceProvider.GetRequiredService<IBookingUseCase>();
            var queueUc = scope.ServiceProvider.GetRequiredService<IQueueUseCase>();
            var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();

            var pat1 = await db.Patients.Include(p => p.UserAccount).FirstAsync(p => p.UserAccount!.UserName == "patient01");
            var doc1 = await db.Doctors.Include(d => d.UserAccount).FirstAsync(d => d.UserAccount!.UserName == "doctor01");
            expectedSpecialtyId = doc1.SpecialtyId;
            expectedDoctorId = doc1.Id;

            var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
            var targetDay = today.AddDays(12);
            followUpDate = targetDay.AddDays(14);

            var shift = new ShiftEntity
            {
                DoctorId = doc1.Id,
                Start = targetDay.ToDateTime(new TimeOnly(8, 0)),
                End = targetDay.ToDateTime(new TimeOnly(11, 0)),
                DurationMinutes = 30,
                ClinicRoom = "P.901"
            };
            db.Shifts.Add(shift);
            await db.SaveChangesAsync();

            var adminActor = new ActorContext(1, "admin", "Admin", UserRole.Admin);
            var docActor = new ActorContext(doc1.UserAccount!.Id, doc1.UserAccount.UserName, doc1.Name, UserRole.Doctor, DoctorId: doc1.Id);

            var vCompleted = await bookingUc.CreateBookingAsync(
                adminActor,
                new(pat1.Id, doc1.Id, shift.Id, targetDay.ToDateTime(new TimeOnly(8, 0)), targetDay.ToDateTime(new TimeOnly(8, 30)), targetDay.ToDateTime(new TimeOnly(8, 0)), "Khám xoang định kỳ", 100, true));
            Assert.True(vCompleted.Success);

            var vPending = await bookingUc.CreateBookingAsync(
                adminActor,
                new(pat1.Id, doc1.Id, shift.Id, targetDay.ToDateTime(new TimeOnly(8, 30)), targetDay.ToDateTime(new TimeOnly(9, 0)), targetDay.ToDateTime(new TimeOnly(8, 30)), "Khám kiểm tra chưa hoàn tất", 100, true));
            Assert.True(vPending.Success);

            var checkedIn = await queueUc.CheckInByCodeAsync(adminActor, vCompleted.Value!.BookingCode);
            Assert.True(checkedIn.Success);
            var calledIn = await queueUc.CallPatientIntoRoomAsync(docActor, vCompleted.Value.Id);
            Assert.True(calledIn.Success);
            var done = await queueUc.CompleteVisitAsync(docActor, new CompleteVisitCommand(vCompleted.Value.Id, expectedDiagnosis, expectedAdvice, followUpDate));
            Assert.True(done.Success);

            completedVisitId = vCompleted.Value.Id;
            nonCompletedVisitId = vPending.Value!.Id;
        }

        // patient01 accesses own Completed visit summary -> 200 with diagnosis & follow-up re-book link
        var patient1Client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(patient1Client, "patient01", DatabaseSeeder.DefaultPassword);

        var summaryResp = await patient1Client.GetAsync($"/Appointments/Summary/{completedVisitId}");
        Assert.Equal(HttpStatusCode.OK, summaryResp.StatusCode);
        var summaryHtml = WebUtility.HtmlDecode(await summaryResp.Content.ReadAsStringAsync());
        Assert.Contains(expectedDiagnosis, summaryHtml);
        Assert.Contains(expectedAdvice, summaryHtml);
        Assert.Contains("Đặt lịch tái khám ngay", summaryHtml);
        var expectedFollowUpIso = followUpDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Contains($"day={expectedFollowUpIso}", summaryHtml);
        Assert.Contains($"specialtyId={expectedSpecialtyId}", summaryHtml);
        Assert.Contains($"doctorId={expectedDoctorId}", summaryHtml);

        // patient01 accessing own non-completed visit summary -> clean redirect to Ticket
        var nonCompletedResp = await patient1Client.GetAsync($"/Appointments/Summary/{nonCompletedVisitId}");
        Assert.Equal(HttpStatusCode.Redirect, nonCompletedResp.StatusCode);
        Assert.Contains($"/Appointments/Ticket/{nonCompletedVisitId}", nonCompletedResp.Headers.Location?.OriginalString ?? "");

        // patient02 trying to access patient01's summary -> AccessDenied / 403
        var patient2Client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(patient2Client, "patient02", DatabaseSeeder.DefaultPassword);

        var idorResp = await patient2Client.GetAsync($"/Appointments/Summary/{completedVisitId}");
        bool idorDenied = idorResp.StatusCode == HttpStatusCode.Forbidden
            || (idorResp.StatusCode == HttpStatusCode.Redirect
                && (idorResp.Headers.Location?.OriginalString ?? "").Contains("/Account/AccessDenied", StringComparison.OrdinalIgnoreCase));
        Assert.True(idorDenied, $"Other patient must be denied on /Appointments/Summary/{completedVisitId}, got {(int)idorResp.StatusCode} ({idorResp.Headers.Location}).");
    }

    [Fact]
    public async Task MinimalSeedMode_BootsWithZeroFakeOperationalData_AndServesCorePagesCleanly()
    {
        var minimalDbPath = Path.Combine(Path.GetTempPath(), $"careflow-web-minimal-{Guid.NewGuid():N}.db");
        try
        {
            using var minimalFactory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.ConfigureServices(services => services.AddDataProtection().UseEphemeralDataProtectionProvider());
                    builder.ConfigureAppConfiguration((_, config) =>
                    {
                        config.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["CareFlow:DatabaseProvider"] = "Sqlite",
                            ["CareFlow:SqlitePath"] = minimalDbPath,
                            ["CareFlow:SeedInitialData"] = "true",
                            ["CareFlow:SeedMode"] = "Minimal"
                        });
                    });
                });

            var publicClient = minimalFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            foreach (var path in new[]
            {
                "/",
                "/Doctors",
                "/Lookup",
                "/QueueBoard"
            })
            {
                var resp = await publicClient.GetAsync(path);
                AssertRedirectsToLogin(resp, requireReturnUrl: true, path);
            }

            foreach (var apiPath in new[]
            {
                "/api/v1/queue/board",
                "/api/v1/schedule/slots?specialtyId=1"
            })
            {
                var resp = await publicClient.GetAsync(apiPath);
                AssertUnauthorizedApi(resp, apiPath);
            }

            Assert.Equal(HttpStatusCode.OK, (await publicClient.GetAsync("/Account/Login")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await publicClient.GetAsync("/Account/Register")).StatusCode);

            var adminClient = minimalFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            await LoginAsync(adminClient, "admin", DatabaseSeeder.DefaultPassword);

            foreach (var path in new[]
            {
                "/",
                "/Doctors",
                "/Lookup",
                "/QueueBoard",
                "/api/v1/queue/board",
                "/api/v1/schedule/slots?specialtyId=1",
                "/Admin/Dashboard",
                "/Staff/CheckIn",
                "/Admin/Outbox",
                "/Admin/SystemTools"
            })
            {
                var resp = await adminClient.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            }

            var analyticsResp = await adminClient.GetAsync("/api/v1/analytics/dashboard");
            Assert.Equal(HttpStatusCode.OK, analyticsResp.StatusCode);
            var analyticsJson = await analyticsResp.Content.ReadAsStringAsync();
            Assert.Contains("\"totalVisits\":0", analyticsJson);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(minimalDbPath)) File.Delete(minimalDbPath); } catch { }
        }
    }

    [Fact]
    public async Task AssistantApi_AndWidgetVisibility_RequireAuth_WorkForPatients_AndEnforceGuardrail()
    {
        // 1. Unauthenticated requests are blocked by the strict auth gate
        var guestClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var unauthHome = await guestClient.GetAsync("/");
        AssertRedirectsToLogin(unauthHome, requireReturnUrl: true, "/");

        var loginResp = await guestClient.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginHtml = await loginResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("cf-assistant-root", loginHtml, StringComparison.Ordinal);

        using (var unauthChatContent = new StringContent(
            JsonSerializer.Serialize(new { message = "Sáng mai khám da liễu lúc 9h có bác sĩ nào trống?" }),
            Encoding.UTF8,
            "application/json"))
        {
            var unauthChatResp = await guestClient.PostAsync("/api/v1/assistant/chat", unauthChatContent);
            AssertUnauthorizedApi(unauthChatResp, "POST /api/v1/assistant/chat");
        }

        // 2. Authenticated patient sees widget on Home, hidden on TV QueueBoard, and can query assistant
        var patientClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        await LoginAsync(patientClient, "patient01", DatabaseSeeder.DefaultPassword);

        var homeResp = await patientClient.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeResp.StatusCode);
        var homeHtml = await homeResp.Content.ReadAsStringAsync();
        Assert.Contains("cf-assistant-root", homeHtml, StringComparison.Ordinal);

        var boardResp = await patientClient.GetAsync("/QueueBoard");
        Assert.Equal(HttpStatusCode.OK, boardResp.StatusCode);
        var boardHtml = await boardResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("cf-assistant-root", boardHtml, StringComparison.Ordinal);

        // Normal scheduling query returns 200 OK with real suggestedSlots and valid quickPickUrl
        using var scheduleContent = new StringContent(
            JsonSerializer.Serialize(new { message = "Sáng mai khám da liễu lúc 9h có bác sĩ nào trống?" }),
            Encoding.UTF8,
            "application/json");
        var scheduleResp = await patientClient.PostAsync("/api/v1/assistant/chat", scheduleContent);
        Assert.Equal(HttpStatusCode.OK, scheduleResp.StatusCode);

        using (var doc = JsonDocument.Parse(await scheduleResp.Content.ReadAsStringAsync()))
        {
            var root = doc.RootElement;
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("reply").GetString()));
            Assert.False(root.GetProperty("guardrailTriggered").GetBoolean());

            var slots = root.GetProperty("suggestedSlots");
            Assert.Equal(JsonValueKind.Array, slots.ValueKind);
            Assert.True(slots.GetArrayLength() > 0, "Expected at least one real suggested slot for Da liễu tomorrow morning.");

            foreach (var slot in slots.EnumerateArray())
            {
                var quickPickUrl = slot.GetProperty("quickPickUrl").GetString();
                Assert.False(string.IsNullOrWhiteSpace(quickPickUrl));
                Assert.StartsWith("/", quickPickUrl!, StringComparison.Ordinal);
                Assert.Contains("specialtyId=", quickPickUrl!, StringComparison.Ordinal);
            }
        }

        // Diagnosis/prescription query triggers strict medical guardrail
        using var guardrailContent = new StringContent(
            JsonSerializer.Serialize(new { message = "Tôi bị bệnh gì và uống thuốc gì?" }),
            Encoding.UTF8,
            "application/json");
        var guardrailResp = await patientClient.PostAsync("/api/v1/assistant/chat", guardrailContent);
        Assert.Equal(HttpStatusCode.OK, guardrailResp.StatusCode);

        using (var doc = JsonDocument.Parse(await guardrailResp.Content.ReadAsStringAsync()))
        {
            var root = doc.RootElement;
            Assert.True(root.GetProperty("guardrailTriggered").GetBoolean());
            Assert.Equal("offline", root.GetProperty("mode").GetString());
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("reply").GetString()));
        }

        // Whitespace-only message returns 400 BadRequest
        using var emptyContent = new StringContent(
            JsonSerializer.Serialize(new { message = "   " }),
            Encoding.UTF8,
            "application/json");
        var emptyResp = await patientClient.PostAsync("/api/v1/assistant/chat", emptyContent);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResp.StatusCode);

        // 3. Authenticated staff (admin, doctor01, reception01) do NOT see the patient assistant widget on Home
        foreach (var staffUser in new[] { "admin", "doctor01", "reception01" })
        {
            var staffClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            await LoginAsync(staffClient, staffUser, DatabaseSeeder.DefaultPassword);

            var staffHomeResp = await staffClient.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, staffHomeResp.StatusCode);
            var staffHomeHtml = await staffHomeResp.Content.ReadAsStringAsync();
            Assert.DoesNotContain("cf-assistant-root", staffHomeHtml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AuthGate_EnforcesLoginEverywhere_AllowsOnlyAuthPagesAndStaticAssets()
    {
        var anonClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // 1. All protected MVC pages redirect unauthenticated users to /Account/Login with ReturnUrl
        foreach (var path in new[]
        {
            "/",
            "/Doctors",
            "/Lookup",
            "/QueueBoard",
            "/swagger",
            "/Appointments",
            "/Doctor/Schedule",
            "/Admin/Dashboard",
            "/Staff/CheckIn"
        })
        {
            var resp = await anonClient.GetAsync(path);
            AssertRedirectsToLogin(resp, requireReturnUrl: true, path);
        }

        // 2. GET /Account/Login renders dedicated full-screen 2-column Auth Gate layout without app nav/realtime/assistant
        var loginResp = await anonClient.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var loginHtml = await loginResp.Content.ReadAsStringAsync();
        Assert.Contains("auth-portal", loginHtml, StringComparison.Ordinal);
        Assert.Contains("auth-tabs", loginHtml, StringComparison.Ordinal);
        Assert.Contains("auth-showcase", loginHtml, StringComparison.Ordinal);
        Assert.Contains("auth-portal-card", loginHtml, StringComparison.Ordinal);
        Assert.Contains("theme-toggle", loginHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("main-nav", loginHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mobile-bottom-nav", loginHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("cf-assistant-root", loginHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("careflow-realtime.js", loginHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("careflow-assistant.js", loginHtml, StringComparison.Ordinal);

        // 3. GET /Account/Login?ReturnUrl=%2FDoctors shows return banner and preserves ReturnUrl on Register link
        var loginReturnResp = await anonClient.GetAsync("/Account/Login?ReturnUrl=%2FDoctors");
        Assert.Equal(HttpStatusCode.OK, loginReturnResp.StatusCode);
        var loginReturnHtml = await loginReturnResp.Content.ReadAsStringAsync();
        Assert.Contains("auth-return-banner", loginReturnHtml, StringComparison.Ordinal);
        Assert.Contains("/Account/Register?returnUrl=%2FDoctors", loginReturnHtml, StringComparison.OrdinalIgnoreCase);

        // 4. GET /Account/Register renders dedicated auth layout with password strength & match controls
        var registerResp = await anonClient.GetAsync("/Account/Register");
        Assert.Equal(HttpStatusCode.OK, registerResp.StatusCode);
        var registerHtml = await registerResp.Content.ReadAsStringAsync();
        Assert.Contains("auth-portal", registerHtml, StringComparison.Ordinal);
        Assert.Contains("auth-tabs", registerHtml, StringComparison.Ordinal);
        Assert.Contains("register-pw-meter", registerHtml, StringComparison.Ordinal);
        Assert.Contains("register-pw-match", registerHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("main-nav", registerHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mobile-bottom-nav", registerHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("careflow-realtime.js", registerHtml, StringComparison.Ordinal);

        // 5. GET /Account/AccessDenied returns 403 directly (not redirect to Login) without realtime script
        var deniedResp = await anonClient.GetAsync("/Account/AccessDenied");
        Assert.Equal(HttpStatusCode.Forbidden, deniedResp.StatusCode);
        Assert.Null(deniedResp.Headers.Location);
        var deniedHtml = await deniedResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("careflow-realtime.js", deniedHtml, StringComparison.Ordinal);

        // 6. GET /Home/Error returns 500 directly (not redirect to Login) without realtime script
        var errorResp = await anonClient.GetAsync("/Home/Error");
        Assert.Equal(HttpStatusCode.InternalServerError, errorResp.StatusCode);
        Assert.Null(errorResp.Headers.Location);
        var errorHtml = await errorResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("careflow-realtime.js", errorHtml, StringComparison.Ordinal);

        // 7. Static assets remain publicly served with 200 OK
        foreach (var asset in new[]
        {
            "/css/careflow.css",
            "/js/careflow-ui.js",
            "/js/careflow-neural.js"
        })
        {
            var assetResp = await anonClient.GetAsync(asset);
            Assert.Equal(HttpStatusCode.OK, assetResp.StatusCode);
        }
    }

    [Fact]
    public async Task AuthGate_Register_Logout_RoleLanding_AndQuickDemoLogin_WorkCleanly()
    {
        // 1. Self-registration creates account, sets auth cookie, redirects 302 to /Doctors, and grants portal access
        var regClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var regGet = await regClient.GetAsync("/Account/Register?returnUrl=%2FDoctors");
        Assert.Equal(HttpStatusCode.OK, regGet.StatusCode);
        var regToken = ExtractAntiForgeryToken(await regGet.Content.ReadAsStringAsync());

        var newUserName = $"pt_{Guid.NewGuid():N}"[..16];
        var regPost = await regClient.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["UserName"] = newUserName,
            ["Password"] = DatabaseSeeder.DefaultPassword,
            ["ConfirmPassword"] = DatabaseSeeder.DefaultPassword,
            ["FullName"] = "Nguyễn Minh Đăng Ký",
            ["Phone"] = "0901234567",
            ["Email"] = $"{newUserName}@example.com",
            ["DateOfBirth"] = "1996-08-20",
            ["Gender"] = "Nam",
            ["Address"] = "123 Lê Lợi, Quận 1, TP.HCM",
            ["ReturnUrl"] = "/Doctors"
        }));
        Assert.Equal(HttpStatusCode.Redirect, regPost.StatusCode);
        Assert.Equal("/Doctors", GetRelativeLocation(regPost));
        Assert.True(
            regPost.Headers.TryGetValues("Set-Cookie", out var regCookies)
            && regCookies.Any(c => c.StartsWith("CareFlow.Auth=", StringComparison.Ordinal)),
            "Expected CareFlow.Auth cookie to be issued after registration.");

        Assert.Equal(HttpStatusCode.OK, (await regClient.GetAsync("/Doctors")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await regClient.GetAsync("/Appointments")).StatusCode);

        // 2. POST /Account/Logout redirects directly to /Account/Login (exact path, no ReturnUrl) and revokes session
        var homeWhileAuth = await regClient.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, homeWhileAuth.StatusCode);
        var logoutToken = ExtractAntiForgeryToken(await homeWhileAuth.Content.ReadAsStringAsync());

        var logoutPost = await regClient.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = logoutToken
        }));
        Assert.Equal(HttpStatusCode.Redirect, logoutPost.StatusCode);
        Assert.Equal("/Account/Login", GetRelativeLocation(logoutPost));

        var homeAfterLogout = await regClient.GetAsync("/");
        AssertRedirectsToLogin(homeAfterLogout, requireReturnUrl: true, "/");

        // 3 & 4. Bare root ReturnUrl=%2F role-based landing AND authenticated GET /Account/Register redirects
        var roleExpectations = new (string UserName, string ExpectedLanding)[]
        {
            ("admin", "/Admin/Dashboard"),
            ("reception01", "/Staff/CheckIn"),
            ("doctor01", "/Doctor/Schedule"),
            ("patient01", "/")
        };

        HttpClient? patientClient = null;
        foreach (var (userName, expectedLanding) in roleExpectations)
        {
            var roleClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            var loginPost = await LoginAsync(roleClient, userName, DatabaseSeeder.DefaultPassword, returnUrl: "/");
            Assert.Equal(expectedLanding, GetRelativeLocation(loginPost));

            if (userName == "patient01")
            {
                patientClient = roleClient;
            }
            else
            {
                var authedReg = await roleClient.GetAsync("/Account/Register");
                Assert.Equal(HttpStatusCode.Redirect, authedReg.StatusCode);
                Assert.Equal(expectedLanding, GetRelativeLocation(authedReg));
            }
        }

        Assert.NotNull(patientClient);
        var patRegDoctors = await patientClient!.GetAsync("/Account/Register?returnUrl=%2FDoctors");
        Assert.Equal(HttpStatusCode.Redirect, patRegDoctors.StatusCode);
        Assert.Equal("/Doctors", GetRelativeLocation(patRegDoctors));

        var patRegOpenRedirect = await patientClient.GetAsync("/Account/Register?returnUrl=https://evil.example");
        Assert.Equal(HttpStatusCode.Redirect, patRegOpenRedirect.StatusCode);
        Assert.Equal("/", GetRelativeLocation(patRegOpenRedirect));

        var patRegSelfLoop = await patientClient.GetAsync("/Account/Register?returnUrl=%2FAccount%2FLogin");
        Assert.Equal(HttpStatusCode.Redirect, patRegSelfLoop.StatusCode);
        Assert.Equal("/", GetRelativeLocation(patRegSelfLoop));

        // 5. POST /Account/QuickDemoLogin works in Development (admin + ReturnUrl=/ -> /Admin/Dashboard)
        var devDemoClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var devLoginPage = await devDemoClient.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, devLoginPage.StatusCode);
        var devDemoToken = ExtractAntiForgeryToken(await devLoginPage.Content.ReadAsStringAsync());

        var devDemoPost = await devDemoClient.PostAsync("/Account/QuickDemoLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = devDemoToken,
            ["account"] = "admin",
            ["returnUrl"] = "/"
        }));
        Assert.Equal(HttpStatusCode.Redirect, devDemoPost.StatusCode);
        Assert.Equal("/Admin/Dashboard", GetRelativeLocation(devDemoPost));

        // 6. POST /Account/QuickDemoLogin returns 404 NotFound in Production environment
        var prodDbPath = Path.Combine(Path.GetTempPath(), $"careflow-web-prod-{Guid.NewGuid():N}.db");
        try
        {
            using var prodFactory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Production");
                    builder.ConfigureServices(services => services.AddDataProtection().UseEphemeralDataProtectionProvider());
                    builder.ConfigureAppConfiguration((_, config) =>
                    {
                        config.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["CareFlow:DatabaseProvider"] = "Sqlite",
                            ["CareFlow:SqlitePath"] = prodDbPath,
                            ["CareFlow:SeedInitialData"] = "true",
                            ["CareFlow:SeedMode"] = "Minimal"
                        });
                    });
                });

            var prodClient = prodFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
            var prodLoginResp = await prodClient.GetAsync("/Account/Login");
            Assert.Equal(HttpStatusCode.OK, prodLoginResp.StatusCode);
            var prodLoginHtml = await prodLoginResp.Content.ReadAsStringAsync();
            Assert.DoesNotContain("QuickDemoLogin", prodLoginHtml, StringComparison.Ordinal);
            var prodToken = ExtractAntiForgeryToken(prodLoginHtml);

            var prodDemoPost = await prodClient.PostAsync("/Account/QuickDemoLogin", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = prodToken,
                ["account"] = "admin",
                ["returnUrl"] = "/"
            }));
            Assert.Equal(HttpStatusCode.NotFound, prodDemoPost.StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(prodDbPath)) File.Delete(prodDbPath); } catch { }
        }
    }

    private static string ExtractAntiForgeryToken(string html)
    {
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(match.Success, "Expected __RequestVerificationToken input in HTML response.");
        return match.Groups[1].Value;
    }

    private static string GetRelativeLocation(HttpResponseMessage response)
    {
        Assert.NotNull(response.Headers.Location);
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
    }

    private static void AssertRedirectsToLogin(HttpResponseMessage response, bool requireReturnUrl, string testedPath)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Redirect,
            $"Expected 302 Redirect to /Account/Login on {testedPath}, got {(int)response.StatusCode}.");
        var location = GetRelativeLocation(response);
        Assert.StartsWith("/Account/Login", location, StringComparison.OrdinalIgnoreCase);
        if (requireReturnUrl)
        {
            Assert.Contains("ReturnUrl=", location, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertUnauthorizedApi(HttpResponseMessage response, string testedPath)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.Unauthorized,
            $"Expected 401 Unauthorized on {testedPath}, got {(int)response.StatusCode} (Location: {response.Headers.Location}).");
        Assert.Null(response.Headers.Location);
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string username, string password, string? returnUrl = null)
    {
        var loginUrl = string.IsNullOrEmpty(returnUrl)
            ? "/Account/Login"
            : $"/Account/Login?ReturnUrl={Uri.EscapeDataString(returnUrl)}";
        var html = await (await client.GetAsync(loginUrl)).Content.ReadAsStringAsync();
        var token = ExtractAntiForgeryToken(html);
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["UserName"] = username,
            ["Password"] = password,
            ["RememberMe"] = "true"
        };
        if (!string.IsNullOrEmpty(returnUrl))
        {
            fields["ReturnUrl"] = returnUrl;
        }

        var post = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        return post;
    }
}
