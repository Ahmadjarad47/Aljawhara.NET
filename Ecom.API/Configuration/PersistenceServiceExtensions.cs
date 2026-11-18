using Ecom.API.Monitoring;
using Ecom.Infrastructure.Data;
using Ecom.Infrastructure.Repositories;
using Ecom.Infrastructure.Repositories.Interfaces;
using Ecom.Infrastructure.UnitOfWork;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecom.API.Configuration;

/// <summary>
/// The database context, the repositories layered over it and the cache they read through.
/// </summary>
public static class PersistenceServiceExtensions
{
    public static IServiceCollection AddPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        // Performance: Enable connection pooling and query optimizations
        services.AddDbContext<EcomDbContext>((serviceProvider, options) =>
        {
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "Database connection is not configured. Set the ConnectionStrings__DefaultConnection environment variable.");
            }

            if (environment.IsProduction())
            {
                var expectedDatabase = configuration["ProductionDatabase:ExpectedName"] ?? "ecom_prod";
                var configuredDatabase = new NpgsqlConnectionStringBuilder(connectionString).Database;
                if (!string.Equals(configuredDatabase, expectedDatabase, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Production database safety check failed. Expected database '{expectedDatabase}'.");
                }
            }

            options.UseNpgsql(connectionString, sqlOptions =>
            {
                // Performance: Enable connection resiliency
                sqlOptions.EnableRetryOnFailure(
                    maxRetryCount: 3,
                    maxRetryDelay: TimeSpan.FromSeconds(30),
                    errorCodesToAdd: null);
                // Performance: Enable query splitting for better performance
                sqlOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
            });
            options.AddInterceptors(serviceProvider.GetRequiredService<DatabaseAuditInterceptor>());
        }, ServiceLifetime.Scoped);

        // Override the DbContext registration to inject IServiceProvider for audit fields.
        // This must stay after AddDbContext: the last registration is the one resolved.
        services.AddScoped(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<DbContextOptions<EcomDbContext>>();
            return new EcomDbContext(options, serviceProvider);
        });

        // Backs the repository read cache and OTP storage.
        services.AddMemoryCache(options =>
        {
            options.SizeLimit = 4096; // Limit cache size
        });

        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        return services;
    }
}
