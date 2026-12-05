using Ecom.Infrastructure.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.OpenApi;
using System.IO.Compression;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace Ecom.API.Configuration;

/// <summary>
/// The HTTP surface: MVC and its JSON contract, upload limits, OpenAPI, CORS,
/// compression, rate limiting, health checks and the Kestrel limits underneath.
/// </summary>
public static class ApiServiceExtensions
{
    public static WebApplicationBuilder AddApiLayer(this WebApplicationBuilder builder)
    {
        builder.Services.AddControllers(options =>
        {
            // Request size limits for security
            options.MaxModelBindingCollectionSize = 100;
        })
        .AddJsonOptions(options =>
        {
            // Performance: Use camelCase for JSON
            options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
            options.JsonSerializerOptions.WriteIndented = false; // Smaller payload in production
        });

        builder.Services.AddHttpContextAccessor();

        // Configure FormOptions for large file uploads (up to 50MB)
        builder.Services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = 50 * 1024 * 1024; // 50 MB
            options.ValueLengthLimit = int.MaxValue;
            options.ValueCountLimit = int.MaxValue;
            options.MultipartHeadersLengthLimit = int.MaxValue;
        });

        builder.Services.AddOpenApiDocumentation();
        builder.Services.AddCorsPolicies(builder.Configuration, builder.Environment);
        builder.Services.AddResponseCompressionPipeline();
        builder.Services.AddRequestRateLimiting();

        builder.Services.AddHealthChecks()
            .AddDbContextCheck<EcomDbContext>(name: "database");

        // Kestrel stands in for request timeouts, which are not configured separately.
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(2);
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
            // Increase max request body size to 50MB for file uploads
            options.Limits.MaxRequestBodySize = 50 * 1024 * 1024; // 50 MB
        });

        return builder;
    }

    private static void AddOpenApiDocumentation(this IServiceCollection services)
    {
        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new()
            {
                Title = "Aljawhara Plus API",
                Version = "v1",
                Description = "HTTP API for the Aljawhara Plus storefront and administration portal."
            });

            c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme()
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "Bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "Enter the JWT access token. Swagger adds the Bearer prefix automatically."
            });

            c.AddSecurityRequirement(document =>
              new OpenApiSecurityRequirement
              {
                  [new OpenApiSecuritySchemeReference("Bearer", document)] = new List<string>()
              });
        });

        services.AddEndpointsApiExplorer();
    }

    private static void AddCorsPolicies(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        var allowedOrigins = configuration.GetSection("CorsSettings:AllowedOrigins").Get<string[]>()
            ?? new[] { "https://aljawharaplus.com", "http://localhost:4200" };

        services.AddCors(options =>
        {
            options.AddPolicy("AllowSpecificOrigins", policy =>
            {
                policy.WithOrigins(allowedOrigins)
                           .AllowAnyMethod()
                           .AllowAnyHeader()
                           .AllowCredentials();
            });

            // Fallback policy for development (remove in production)
            if (environment.IsDevelopment())
            {
                options.AddPolicy("AllowAll", policy =>
                {
                    policy.WithOrigins(allowedOrigins)
                          .AllowAnyMethod()
                          .AllowAnyHeader()
                          .AllowCredentials(); // Allow credentials for JWT tokens
                });
            }
        });
    }

    private static void AddResponseCompressionPipeline(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
                new[] { "application/json", "application/xml", "text/plain", "text/css", "application/javascript" });
        });

        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
    }

    private static void AddRequestRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            // Authenticated callers are limited per account, anonymous ones per IP.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var userId = context.User.Identity?.IsAuthenticated == true
                    ? context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    : null;
                var key = string.IsNullOrEmpty(userId)
                    ? $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}"
                    : $"user:{userId}";
                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: key,
                    factory: partition => new FixedWindowRateLimiterOptions
                    {
                        AutoReplenishment = true,
                        PermitLimit = 100, // Requests per window
                        Window = TimeSpan.FromMinutes(1) // Time window
                    });
            });

            static RateLimitPartition<string> PerClient(HttpContext context, int permits, TimeSpan window) =>
                RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, AutoReplenishment = true });

            options.AddPolicy("auth-login", context => PerClient(context, 20, TimeSpan.FromMinutes(5)));
            options.AddPolicy("auth-issue", context => PerClient(context, 10, TimeSpan.FromMinutes(5)));
            options.AddPolicy("auth-verify", context => PerClient(context, 20, TimeSpan.FromMinutes(5)));
            options.AddPolicy("auth-refresh", context => PerClient(context, 40, TimeSpan.FromMinutes(1)));
            options.AddPolicy("contact", context => PerClient(context, 3, TimeSpan.FromMinutes(10)));

            options.OnRejected = async (context, token) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await context.HttpContext.Response.WriteAsync("Rate limit exceeded. Please try again later.", token);
            };
        });
    }
}
