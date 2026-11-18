using Ecom.API.HostedServices;

namespace Ecom.API.Configuration;

/// <summary>
/// The long-running workers. None of them run under the Testing environment, where a
/// test host would otherwise start polling Sadad and sending notifications.
/// </summary>
public static class BackgroundWorkerExtensions
{
    public static IServiceCollection AddBackgroundWorkers(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        if (!environment.IsEnvironment("Testing"))
        {
            services.AddHostedService<SadadPaymentStatusCheckerService>();
            services.AddHostedService<PaymentOrchestrationWorker>();
            services.AddHostedService<TelegramOrderNotificationWorker>();
        }

        if (environment.IsProduction() && configuration.GetValue("DatabaseBackup:Enabled", true))
        {
            services.AddOptions<DatabaseBackupOptions>()
                .Bind(configuration.GetSection("DatabaseBackup"))
                .Validate(o => Path.IsPathFullyQualified(o.Directory), "DatabaseBackup:Directory must be an absolute path.")
                .Validate(o => o.HourUtc is >= 0 and <= 23, "DatabaseBackup:HourUtc must be between 0 and 23.")
                .Validate(o => o.RetentionCount >= 1 && o.TimeoutMinutes >= 1, "Backup retention count and timeout must be positive.")
                .ValidateOnStart();
            services.AddHostedService<PostgresBackupService>();
        }

        return services;
    }
}
