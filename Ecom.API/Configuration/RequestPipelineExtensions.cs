using Ecom.API.Middleware;
using Ecom.API.Monitoring;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Ecom.API.Configuration;

/// <summary>
/// The request pipeline and the endpoints on the end of it. Middleware order is
/// behaviour here, so the sequence below is deliberate: headers before compression,
/// CORS before authentication, rate limiting between authentication and authorization.
/// </summary>
public static class RequestPipelineExtensions
{
    public static WebApplication UseEcomPipeline(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseMiddleware<MonitoringMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();

        // Performance: Enable response compression (must be before other middleware)
        app.UseResponseCompression();

        if (!app.Environment.IsDevelopment())
            app.UseHttpsRedirection();

        // Security: CORS (must be before authentication)
        // Always use AllowSpecificOrigins to ensure CORS headers are sent
        app.UseCors("AllowSpecificOrigins");

        // Swagger is available by default for development and can be explicitly
        // enabled for a controlled production deployment with Swagger__Enabled=true.
        var swaggerEnabled = app.Environment.IsDevelopment()
            || app.Configuration.GetValue<bool>("Swagger:Enabled");
        if (swaggerEnabled)
        {
            app.UseSwagger();
            app.UseSwaggerUI(c =>
            {
                c.SwaggerEndpoint("/swagger/v1/swagger.json", "Aljawhara Plus API v1");
                c.RoutePrefix = "swagger";
                c.DocumentTitle = "Aljawhara Plus API";
                c.DisplayRequestDuration();
                c.EnablePersistAuthorization();
            });
        }

        app.UseAuthentication();
        // Authentication supplies the stable account ID; sensitive endpoint policies still use the client IP.
        app.UseRateLimiter();
        app.UseAuthorization();
        app.UseStaticFiles();

        app.Lifetime.ApplicationStarted.Register(() => app.Logger.LogInformation("Application started"));
        app.Lifetime.ApplicationStopping.Register(() => app.Logger.LogInformation("Application stopping"));

        return app;
    }

    public static WebApplication MapEcomEndpoints(this WebApplication app)
    {
        // Only the empty dashboard shell and assets are public. All monitoring data requires an Admin JWT.
        app.MapGet("/admin/monitoring", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(Path.Combine(app.Environment.WebRootPath, "monitoring", "index.html"), "text/html");
        }).AllowAnonymous();

        // Controllers use the global limit and can opt into a stricter endpoint policy.
        app.MapControllers();

        app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = WriteHealthReportAsync });

        return app;
    }

    private static Task WriteHealthReportAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var result = System.Text.Json.JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                duration = e.Value.Duration.ToString()
            })
        });
        return context.Response.WriteAsync(result);
    }
}
