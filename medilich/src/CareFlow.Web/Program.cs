using CareFlow.Application.Realtime;
using CareFlow.Application.UseCases;
using CareFlow.Infrastructure;
using CareFlow.Infrastructure.Assistant;
using CareFlow.Infrastructure.Data;
using CareFlow.Web.Background;
using CareFlow.Web.Hubs;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IRealtimeNotifier, SignalRRealtimeNotifier>();
builder.Services.AddHostedService<ReminderBackgroundService>();
builder.Services.AddCareFlowInfrastructure(
    builder.Configuration,
    builder.Environment.ContentRootPath,
    builder.Environment.IsDevelopment());
builder.Services.AddHttpClient<IGeminiTextClient, GeminiRestClient>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "CareFlow.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        // For non-HTML endpoints (/api, /openapi, /hubs), return clean 401/403 instead of HTML redirect
        static bool IsNonHtmlEndpoint(PathString path) =>
            path.StartsWithSegments("/api")
            || path.StartsWithSegments("/openapi")
            || path.StartsWithSegments("/hubs");

        options.Events.OnRedirectToLogin = ctx =>
        {
            if (IsNonHtmlEndpoint(ctx.Request.Path))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (IsNonHtmlEndpoint(ctx.Request.Path))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
            ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("AdminOnly", p => p.RequireRole("Admin"))
    .AddPolicy("DoctorOnly", p => p.RequireRole("Doctor"))
    .AddPolicy("PatientOnly", p => p.RequireRole("Patient"))
    .AddPolicy("StaffOnly", p => p.RequireRole("Admin", "Receptionist", "Doctor"))
    .AddPolicy("FrontDeskOrAdmin", p => p.RequireRole("Admin", "Receptionist"))
    .SetFallbackPolicy(new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build());

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var dbOpts = scope.ServiceProvider.GetRequiredService<CareFlowDatabaseOptions>();
    var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        await seeder.EnsureCreatedAndSeedAsync(dbOpts.SeedInitialData, dbOpts.SeedMode);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Không thể khởi tạo cơ sở dữ liệu CareFlow ({Provider}).", dbOpts.Provider);
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapHub<ScheduleHub>("/hubs/schedule");
app.MapControllers();
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

public partial class Program;
