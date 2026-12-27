using System.Globalization;
using CareFlow.Application.Realtime;
using CareFlow.Application.UseCases;
using CareFlow.Infrastructure.Assistant;
using CareFlow.Infrastructure.Concurrency;
using CareFlow.Infrastructure.Data;
using CareFlow.Infrastructure.Security;
using CareFlow.Infrastructure.UseCases;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CareFlow.Infrastructure;

public sealed class CareFlowDatabaseOptions
{
    public string Provider { get; set; } = "Sqlite";
    public string SqlitePath { get; set; } = "App_Data/careflow.db";
    public bool SeedInitialData { get; set; } = true;
    public string SeedMode { get; set; } = "FullSample";
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCareFlowInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRootPath,
        bool isDevelopment)
    {
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetService<IConfiguration>() ?? configuration;
            var section = cfg.GetSection("CareFlow");
            var provider = section["DatabaseProvider"] ?? (isDevelopment ? "Sqlite" : "SqlServer");
            var seedInitial = bool.TryParse(section["SeedInitialData"], out var s) ? s : isDevelopment;
            var sqliteRelative = section["SqlitePath"] ?? "App_Data/careflow.db";
            var seedMode = section["SeedMode"] ?? "FullSample";

            return new CareFlowDatabaseOptions
            {
                Provider = provider,
                SqlitePath = sqliteRelative,
                SeedInitialData = seedInitial,
                SeedMode = seedMode
            };
        });

        services.AddDbContext<CareFlowDbContext>((sp, options) =>
        {
            var cfg = sp.GetService<IConfiguration>() ?? configuration;
            var dbOpts = sp.GetRequiredService<CareFlowDatabaseOptions>();

            if (string.Equals(dbOpts.Provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                var sqlConn = cfg.GetConnectionString("SqlServer")
                    ?? throw new InvalidOperationException("Chưa cấu hình ConnectionStrings:SqlServer cho chế độ SQL Server.");
                options.UseSqlServer(sqlConn);
            }
            else
            {
                var explicitSqlite = cfg.GetConnectionString("Sqlite");
                if (!string.IsNullOrWhiteSpace(explicitSqlite))
                {
                    options.UseSqlite(explicitSqlite);
                }
                else
                {
                    var fullPath = Path.IsPathRooted(dbOpts.SqlitePath)
                        ? dbOpts.SqlitePath
                        : Path.Combine(contentRootPath, dbOpts.SqlitePath);
                    var dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    options.UseSqlite($"Data Source={fullPath}");
                }
            }
        });

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetService<IConfiguration>() ?? configuration;
            var apiKey = cfg["CareFlow:Gemini:ApiKey"];
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                apiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
            }

            var model = cfg["CareFlow:Gemini:Model"];
            if (string.IsNullOrWhiteSpace(model))
            {
                model = "gemini-2.5-flash";
            }

            var baseUrl = cfg["CareFlow:Gemini:BaseUrl"];
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                baseUrl = "https://generativelanguage.googleapis.com";
            }

            var timeoutSeconds = int.TryParse(
                cfg["CareFlow:Gemini:TimeoutSeconds"],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsedTimeout) && parsedTimeout > 0
                ? parsedTimeout
                : 12;

            var maxRequests = int.TryParse(
                cfg["CareFlow:Gemini:MaxRequestsPerMinutePerClient"],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsedMaxRequests) && parsedMaxRequests > 0
                ? parsedMaxRequests
                : 15;

            return new GeminiOptions
            {
                ApiKey = apiKey?.Trim() ?? string.Empty,
                Model = model.Trim(),
                BaseUrl = baseUrl.Trim(),
                TimeoutSeconds = timeoutSeconds,
                MaxRequestsPerMinutePerClient = maxRequests
            };
        });

        services.AddSingleton<KeyedAsyncLock>();
        services.AddSingleton<LoginAttemptGuard>();
        services.AddSingleton(sp => new ChatAssistantRateLimiter(
            sp.GetRequiredService<GeminiOptions>().MaxRequestsPerMinutePerClient,
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPasswordHasher<AppUserEntity>, PasswordHasher<AppUserEntity>>();
        services.TryAddSingleton<IRealtimeNotifier, NullRealtimeNotifier>();
        services.TryAddSingleton<IGeminiTextClient>(sp => new GeminiRestClient(
            new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }),
            sp.GetRequiredService<GeminiOptions>(),
            sp.GetRequiredService<ILogger<GeminiRestClient>>()));

        services.AddScoped<DatabaseSeeder>();
        services.AddScoped<IScheduleUseCase, ScheduleUseCase>();
        services.AddScoped<IBookingUseCase, BookingUseCase>();
        services.AddScoped<IAuthUseCase, AuthUseCase>();
        services.AddScoped<IClinicAdminUseCase, ClinicAdminUseCase>();
        services.AddScoped<IAnalyticsUseCase, AnalyticsUseCase>();
        services.AddScoped<IAuditLogUseCase, AuditLogUseCase>();
        services.AddScoped<INotificationUseCase, NotificationUseCase>();
        services.AddScoped<IWaitlistUseCase, WaitlistUseCase>();
        services.AddScoped<IBlockoutUseCase, BlockoutUseCase>();
        services.AddScoped<IQuickSearchUseCase, QuickSearchUseCase>();
        services.AddScoped<IQueueUseCase, QueueUseCase>();
        services.AddScoped<IOutboxUseCase, OutboxUseCase>();
        services.AddScoped<IFamilyUseCase, FamilyUseCase>();
        services.AddScoped<IFeedbackUseCase, FeedbackUseCase>();
        services.AddScoped<ISystemToolsUseCase, SystemToolsUseCase>();
        services.AddScoped<IChatAssistantUseCase, ChatAssistantUseCase>();

        return services;
    }
}
