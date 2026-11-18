using Ecom.API.Hosting;
using Ecom.API.Monitoring;

namespace Ecom.API.Configuration;

/// <summary>
/// Reverse-proxy trust, data protection and the in-process monitoring pipeline:
/// the event store, request/log capture and the workers that persist and health-check it.
/// </summary>
public static class ObservabilityServiceExtensions
{
    public static WebApplicationBuilder AddObservability(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<ForwardedHeadersOptions>(TrustedReverseProxy.Configure);
        builder.Services.AddDataProtection();

        builder.Services.AddOptions<MonitoringOptions>()
            .Bind(builder.Configuration.GetSection("Monitoring"))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Directory), "Monitoring:Directory is required.")
            .Validate(o => o.RetentionDays is >= 1 and <= 90 && o.MaxFiles is >= 2 and <= 1000,
                "Monitoring retention must be 1-90 days and MaxFiles 2-1000.")
            .Validate(o => o.MaxFileBytes is >= 65536 and <= 104857600 && o.RecentEventLimit is >= 100 and <= 50000,
                "Monitoring file size must be 64KB-100MB and recent event limit 100-50000.")
            .Validate(o => o.QueueCapacity is >= 100 and <= 100000 && o.HealthIntervalSeconds is >= 10 and <= 300 &&
                o.SlowRequestMilliseconds >= 1, "Invalid monitoring queue, health interval or slow request threshold.")
            .ValidateOnStart();

        builder.Services.AddSingleton<MonitoringStore>();
        builder.Services.AddSingleton<MonitoringState>();
        builder.Services.AddSingleton<ILoggerProvider, MonitoringLoggerProvider>();
        builder.Logging.AddFilter<MonitoringLoggerProvider>(null, LogLevel.Information);
        builder.Services.AddHostedService<MonitoringPersistenceWorker>();
        builder.Services.AddHostedService<MonitoringHealthWorker>();
        builder.Services.AddScoped<DatabaseAuditInterceptor>();
        builder.Services.AddTransient<MonitoringHttpHandler>();
        // Apply safe outbound metadata logging to every factory-created HTTP client.
        builder.Services.ConfigureHttpClientDefaults(client => client.AddHttpMessageHandler<MonitoringHttpHandler>());

        return builder;
    }
}
