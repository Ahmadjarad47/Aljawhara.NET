namespace Ecom.API.Middleware;

/// <summary>
/// Response hardening for every request: no-store on the API surface, the standard
/// security headers, a production-only CSP and HSTS, and removal of server banners.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IWebHostEnvironment environment)
{
    private const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data: https:; " +
        "font-src 'self' data:;";

    private const string SwaggerContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "font-src 'self' data:;";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            // Prices, stock, identity, cart preparation and payment responses must never enter a shared/browser response cache.
            context.Response.Headers.CacheControl = "no-store";
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
        }

        context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
        context.Response.Headers.Append("X-Frame-Options", "DENY");
        context.Response.Headers.Append("X-XSS-Protection", "1; mode=block");
        context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
        context.Response.Headers.Append("Permissions-Policy", "geolocation=(), microphone=(), camera=()");

        // Content Security Policy - Note: CSP is typically handled by the frontend application.
        // We only set it in production for additional security. In development, we skip it
        // to avoid conflicts with the frontend's CSP configuration.
        if (!environment.IsDevelopment())
        {
            var policy = context.Request.Path.StartsWithSegments("/swagger")
                ? SwaggerContentSecurityPolicy
                : ContentSecurityPolicy;
            context.Response.Headers.Append("Content-Security-Policy", policy);
        }

        // Remove server header for security
        context.Response.Headers.Remove("Server");
        context.Response.Headers.Remove("X-Powered-By");

        if (context.Request.IsHttps && !environment.IsDevelopment())
            context.Response.Headers.Append("Strict-Transport-Security", "max-age=31536000; includeSubDomains; preload");

        await next(context);
    }
}
