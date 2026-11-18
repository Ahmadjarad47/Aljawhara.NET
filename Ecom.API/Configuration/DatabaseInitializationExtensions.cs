using Ecom.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Ecom.API.Configuration;

/// <summary>
/// Migration and identity seeding at startup. Skipped under Testing, where the test
/// host owns its own database lifecycle.
/// </summary>
public static class DatabaseInitializationExtensions
{
    public static async Task<WebApplication> InitializeDatabaseAsync(this WebApplication app)
    {
        if (app.Environment.IsEnvironment("Testing"))
            return app;

        using var scope = app.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<EcomDbContext>();

        await context.Database.MigrateAsync();
        await DataSeeder.InitializeIdentityAsync(scope.ServiceProvider);

        return app;
    }
}
