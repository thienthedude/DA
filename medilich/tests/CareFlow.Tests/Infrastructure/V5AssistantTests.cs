using System.Globalization;
using System.Net;
using System.Text;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Assistant;
using CareFlow.Infrastructure.Data;
using CareFlow.Infrastructure.UseCases;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CareFlow.Tests.Infrastructure;

public sealed class V5AssistantTests
{
    private sealed class MutableClock(DateTimeOffset utc) : TimeProvider
    {
        private DateTimeOffset _utc = utc;
        public override DateTimeOffset GetUtcNow() => _utc;
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }
        public Dictionary<string, string[]> LastHeaders { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastHeaders = request.Headers.ToDictionary(
                h => h.Key,
                h => h.Value.ToArray(),
                StringComparer.OrdinalIgnoreCase);
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return await responder(request, cancellationToken);
        }
    }

    private sealed class FakeGeminiTextClient(
        bool isConfigured,
        Func<GeminiGenerateRequest, GeminiGenerateResponse>? handler = null) : IGeminiTextClient
    {
        public bool IsConfigured => isConfigured;
        public int CallCount { get; private set; }
        public GeminiGenerateRequest? LastRequest { get; private set; }

        public Task<GeminiGenerateResponse> GenerateTextAsync(
            GeminiGenerateRequest request,
            CancellationToken ct = default)
        {
            CallCount++;
            LastRequest = request;
            var response = handler is not null
                ? handler(request)
                : new GeminiGenerateResponse(false, null, "NotConfigured");
            return Task.FromResult(response);
        }
    }

    private static async Task<(SqliteConnection Connection, CareFlowDbContext Db, MutableClock Clock, ScheduleUseCase ScheduleUseCase)> CreateMinimalInMemoryContextAsync(
        DateTimeOffset? initialUtc = null)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CareFlowDbContext>()
            .UseSqlite(connection)
            .Options;

        var clock = new MutableClock(initialUtc ?? new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero)); // 08:00 UTC+7
        var db = new CareFlowDbContext(options);
        var seeder = new DatabaseSeeder(db, new PasswordHasher<AppUserEntity>(), clock);
        await seeder.EnsureCreatedAndSeedAsync(seedInitialData: true, seedMode: "Minimal");

        var scheduleUseCase = new ScheduleUseCase(db, clock);
        return (connection, db, clock, scheduleUseCase);
    }

    [Fact]
    public async Task GeminiRestClient_SendsHeaderKey_SkipsThoughtParts_AndHandlesErrorsGracefully()
    {
        var options = new GeminiOptions
        {
            ApiKey = "test-header-key-careflow-v5",
            Model = "gemini-2.5-flash",
            BaseUrl = "https://generativelanguage.googleapis.com",
            TimeoutSeconds = 5
        };

        // 1. Success path: header key only (not in URL), thought parts skipped
        const string successPayload = """
            {
              "candidates": [
                {
                  "content": {
                    "role": "model",
                    "parts": [
                      { "thought": true, "text": "Suy luận nội bộ không được hiển thị." },
                      { "text": "Xin chào! Bạn có thể chọn khung giờ trống bên dưới để đặt lịch nhanh." }
                    ]
                  }
                }
              ]
            }
            """;

        using (var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(successPayload, Encoding.UTF8, "application/json")
            })))
        using (var httpClient = new HttpClient(handler))
        {
            var client = new GeminiRestClient(httpClient, options, NullLogger<GeminiRestClient>.Instance);
            Assert.True(client.IsConfigured);

            var result = await client.GenerateTextAsync(new GeminiGenerateRequest(
                SystemInstruction: "Bạn là Trợ lý đặt lịch CareFlow.",
                UserPrompt: "Sáng mai có lịch trống không?",
                History: [new ChatTurnDto("user", "Xin chào"), new ChatTurnDto("assistant", "Chào bạn!")]));

            Assert.True(result.Success);
            Assert.Equal("Xin chào! Bạn có thể chọn khung giờ trống bên dưới để đặt lịch nhanh.", result.Text);
            Assert.DoesNotContain("Suy luận nội bộ", result.Text!, StringComparison.Ordinal);

            Assert.NotNull(handler.LastRequestUri);
            Assert.Contains("/v1beta/models/gemini-2.5-flash:generateContent", handler.LastRequestUri!.AbsoluteUri, StringComparison.Ordinal);
            Assert.True(string.IsNullOrEmpty(handler.LastRequestUri.Query));
            Assert.DoesNotContain(options.ApiKey, handler.LastRequestUri.AbsoluteUri, StringComparison.Ordinal);

            Assert.True(handler.LastHeaders.TryGetValue("x-goog-api-key", out var headerValues));
            Assert.Equal(options.ApiKey, Assert.Single(headerValues));
        }

        // 2. HTTP 429 TooManyRequests -> graceful failure without throwing
        using (var handler429 = new StubHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.TooManyRequests))))
        using (var httpClient = new HttpClient(handler429))
        {
            var client = new GeminiRestClient(httpClient, options, NullLogger<GeminiRestClient>.Instance);
            var res429 = await client.GenerateTextAsync(new GeminiGenerateRequest("Sys", "Hỏi lịch"));
            Assert.False(res429.Success);
            Assert.Null(res429.Text);
            Assert.Equal("Http429", res429.FailureReason);
        }

        // 3. HTTP 500 InternalServerError -> graceful failure without throwing
        using (var handler500 = new StubHttpMessageHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.InternalServerError))))
        using (var httpClient = new HttpClient(handler500))
        {
            var client = new GeminiRestClient(httpClient, options, NullLogger<GeminiRestClient>.Instance);
            var res500 = await client.GenerateTextAsync(new GeminiGenerateRequest("Sys", "Hỏi lịch"));
            Assert.False(res500.Success);
            Assert.Null(res500.Text);
            Assert.Equal("Http500", res500.FailureReason);
        }

        // 4. Network exception -> graceful failure without throwing
        using (var handlerEx = new StubHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("Simulated transport error"))))
        using (var httpClient = new HttpClient(handlerEx))
        {
            var client = new GeminiRestClient(httpClient, options, NullLogger<GeminiRestClient>.Instance);
            var resEx = await client.GenerateTextAsync(new GeminiGenerateRequest("Sys", "Hỏi lịch"));
            Assert.False(resEx.Success);
            Assert.Null(resEx.Text);
            Assert.Equal("NetworkError", resEx.FailureReason);
        }
    }

    [Fact]
    public async Task ChatAssistantUseCase_OnlineGeminiMode_ReturnsGeminiReplyAndRealSlotCards()
    {
        var (connection, db, clock, scheduleUseCase) = await CreateMinimalInMemoryContextAsync();
        await using var _ = connection;
        await using var __ = db;

        const string geminiText = "Sáng mai chuyên khoa Da liễu có bác sĩ trống lúc 09:00. Bạn có thể bấm vào thẻ khung giờ bên dưới để đặt lịch ngay.";
        var fakeGemini = new FakeGeminiTextClient(
            isConfigured: true,
            _ => new GeminiGenerateResponse(true, geminiText));
        var rateLimiter = new ChatAssistantRateLimiter(maxRequestsPerMinute: 15, clock);
        var useCase = new ChatAssistantUseCase(scheduleUseCase, fakeGemini, rateLimiter, clock);

        var result = await useCase.AskAsync(
            actor: null,
            new ChatAssistantRequest("Sáng mai khám da liễu lúc 9h có bác sĩ nào trống?"),
            clientKey: "127.0.0.1");

        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        var reply = result.Value!;
        Assert.Equal("gemini", reply.Mode);
        Assert.False(reply.GuardrailTriggered);
        Assert.Equal(geminiText, reply.Reply);
        Assert.NotEmpty(reply.SuggestedSlots);

        foreach (var slot in reply.SuggestedSlots)
        {
            Assert.StartsWith("/", slot.QuickPickUrl, StringComparison.Ordinal);
            Assert.Contains("specialtyId=", slot.QuickPickUrl, StringComparison.Ordinal);
            Assert.Equal("Da liễu", slot.SpecialtyName);
            Assert.False(string.IsNullOrWhiteSpace(slot.DoctorName));
        }

        Assert.Equal(1, fakeGemini.CallCount);
        Assert.NotNull(fakeGemini.LastRequest);
        var sysPrompt = fakeGemini.LastRequest!.SystemInstruction;
        Assert.Contains("Da liễu", sysPrompt, StringComparison.Ordinal);
        Assert.Contains(reply.SuggestedSlots[0].DoctorName, sysPrompt, StringComparison.Ordinal);
        Assert.Contains(reply.SuggestedSlots[0].Start.ToString("HH:mm", CultureInfo.InvariantCulture), sysPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatAssistantUseCase_OfflineAndFailureFallback_StillReturnsRealSlotCards()
    {
        var (connection, db, clock, scheduleUseCase) = await CreateMinimalInMemoryContextAsync();
        await using var _ = connection;
        await using var __ = db;

        var rateLimiter = new ChatAssistantRateLimiter(maxRequestsPerMinute: 15, clock);

        // Case 1: No API key configured (IsConfigured == false)
        var unconfiguredGemini = new FakeGeminiTextClient(isConfigured: false);
        var offlineUseCase = new ChatAssistantUseCase(scheduleUseCase, unconfiguredGemini, rateLimiter, clock);

        var offlineRes = await offlineUseCase.AskAsync(
            actor: null,
            new ChatAssistantRequest("Sáng mai khám da liễu lúc 9h có bác sĩ nào trống?"),
            clientKey: "10.0.0.1");

        Assert.True(offlineRes.Success);
        Assert.NotNull(offlineRes.Value);
        Assert.Equal("offline", offlineRes.Value!.Mode);
        Assert.False(offlineRes.Value.GuardrailTriggered);
        Assert.False(string.IsNullOrWhiteSpace(offlineRes.Value.Reply));
        Assert.NotEmpty(offlineRes.Value.SuggestedSlots);
        Assert.Equal(0, unconfiguredGemini.CallCount);
        Assert.All(offlineRes.Value.SuggestedSlots, slot =>
        {
            Assert.Equal("Da liễu", slot.SpecialtyName);
            Assert.StartsWith("/", slot.QuickPickUrl, StringComparison.Ordinal);
        });

        // Case 2: API key configured but remote request fails (simulated network outage)
        var failingGemini = new FakeGeminiTextClient(
            isConfigured: true,
            _ => new GeminiGenerateResponse(false, null, "NetworkError"));
        var outageUseCase = new ChatAssistantUseCase(scheduleUseCase, failingGemini, rateLimiter, clock);

        var outageRes = await outageUseCase.AskAsync(
            actor: null,
            new ChatAssistantRequest("Sáng mai khám da liễu lúc 9h có bác sĩ nào trống?"),
            clientKey: "10.0.0.2");

        Assert.True(outageRes.Success);
        Assert.NotNull(outageRes.Value);
        Assert.Equal("offline", outageRes.Value!.Mode);
        Assert.False(outageRes.Value.GuardrailTriggered);
        Assert.False(string.IsNullOrWhiteSpace(outageRes.Value.Reply));
        Assert.NotEmpty(outageRes.Value.SuggestedSlots);
        Assert.Equal(1, failingGemini.CallCount);
        Assert.Equal(
            offlineRes.Value.SuggestedSlots.Select(s => (s.DoctorId, s.Start, s.End)),
            outageRes.Value.SuggestedSlots.Select(s => (s.DoctorId, s.Start, s.End)));
    }

    [Fact]
    public async Task ChatAssistantUseCase_MedicalDiagnosisGuardrail_RefusesWithoutCallingGemini()
    {
        var (connection, db, clock, scheduleUseCase) = await CreateMinimalInMemoryContextAsync();
        await using var _ = connection;
        await using var __ = db;

        var fakeGemini = new FakeGeminiTextClient(
            isConfigured: true,
            _ => new GeminiGenerateResponse(true, "Should never be invoked"));
        var rateLimiter = new ChatAssistantRateLimiter(maxRequestsPerMinute: 15, clock);
        var useCase = new ChatAssistantUseCase(scheduleUseCase, fakeGemini, rateLimiter, clock);

        var result = await useCase.AskAsync(
            actor: null,
            new ChatAssistantRequest("Tôi bị đau họng sốt cao là bị bệnh gì, uống thuốc gì?"),
            clientKey: "10.0.0.3");

        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        var reply = result.Value!;
        Assert.True(reply.GuardrailTriggered);
        Assert.Equal("offline", reply.Mode);
        Assert.Equal(0, fakeGemini.CallCount);
        Assert.Contains("không thể chẩn đoán", reply.Reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tai Mũi Họng", reply.Reply, StringComparison.Ordinal);

        Assert.NotEmpty(reply.SuggestedSlots);
        Assert.All(reply.SuggestedSlots, slot =>
        {
            Assert.Equal("Tai Mũi Họng", slot.SpecialtyName);
            Assert.StartsWith("/", slot.QuickPickUrl, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ChatAssistantUseCase_RateLimiter_EnforcesPerClientQuota()
    {
        var (connection, db, clock, scheduleUseCase) = await CreateMinimalInMemoryContextAsync();
        await using var _ = connection;
        await using var __ = db;

        var fakeGemini = new FakeGeminiTextClient(isConfigured: false);
        var rateLimiter = new ChatAssistantRateLimiter(maxRequestsPerMinute: 2, clock);
        var useCase = new ChatAssistantUseCase(scheduleUseCase, fakeGemini, rateLimiter, clock);

        var first = await useCase.AskAsync(null, new ChatAssistantRequest("Xin chào"), clientKey: "203.0.113.10");
        var second = await useCase.AskAsync(null, new ChatAssistantRequest("Giờ làm việc của phòng khám?"), clientKey: "203.0.113.10");
        var third = await useCase.AskAsync(null, new ChatAssistantRequest("Tra cứu mã đặt lịch ở đâu?"), clientKey: "203.0.113.10");

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.False(third.Success);
        Assert.Equal(AppErrorCode.RateLimited, third.ErrorCode);

        // Separate client maintains independent quota
        var otherClient = await useCase.AskAsync(null, new ChatAssistantRequest("Xin chào"), clientKey: "203.0.113.11");
        Assert.True(otherClient.Success);

        // After the 1-minute sliding window expires, original client is allowed again
        clock.Advance(TimeSpan.FromSeconds(61));
        var afterWindow = await useCase.AskAsync(null, new ChatAssistantRequest("Xin chào"), clientKey: "203.0.113.10");
        Assert.True(afterWindow.Success);
    }
}
