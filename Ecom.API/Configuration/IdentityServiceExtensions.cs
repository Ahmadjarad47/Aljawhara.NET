using Ecom.Application.Services;
using Ecom.Domain.Entity;
using Ecom.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Text;

namespace Ecom.API.Configuration;

/// <summary>
/// Identity rules, JWT bearer validation with its live-session check, and the role policies.
/// </summary>
public static class IdentityServiceExtensions
{
    public static IServiceCollection AddIdentityAndAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddIdentity<AppUsers, IdentityRole>(options =>
        {
            // Enhanced password requirements for security
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = true;
            options.Password.RequireNonAlphanumeric = true; // Require special characters
            options.Password.RequiredLength = 8; // Increased minimum length
            options.Password.RequiredUniqueChars = 1;

            // Security: Lockout settings
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.AllowedForNewUsers = true;

            // Security: User settings
            options.User.RequireUniqueEmail = true;
            options.SignIn.RequireConfirmedEmail = false; // Set to true if email confirmation is implemented
            options.SignIn.RequireConfirmedPhoneNumber = false;

            // Security: Token settings
            options.Tokens.EmailConfirmationTokenProvider = TokenOptions.DefaultEmailProvider;
            options.Tokens.PasswordResetTokenProvider = TokenOptions.DefaultProvider;

            // UsernameValidator handles allowed characters, including Arabic names.
            options.User.AllowedUserNameCharacters = string.Empty;
        })
        .AddEntityFrameworkStores<EcomDbContext>()
        .AddUserValidator<UsernameValidator>()
        .AddDefaultTokenProviders();

        var jwtSettings = configuration.GetSection("JwtSettings");
        if (!environment.IsEnvironment("Testing"))
        {
            var guestDerivationKey = configuration["CheckoutSecurity:GuestTokenDerivationKey"];
            if (string.IsNullOrWhiteSpace(guestDerivationKey) || Encoding.UTF8.GetByteCount(guestDerivationKey) < 32)
                throw new InvalidOperationException("CheckoutSecurity:GuestTokenDerivationKey must be supplied by the deployment secret store and contain at least 32 bytes.");
        }

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            var secretKey = jwtSettings["SecretKey"];
            if (string.IsNullOrWhiteSpace(secretKey) || Encoding.UTF8.GetByteCount(secretKey) < 32)
                throw new InvalidOperationException("JwtSettings:SecretKey must be supplied by the deployment secret store and contain at least 32 bytes.");

            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey!)),
                ValidateIssuer = true,
                ValidIssuer = jwtSettings["Issuer"],
                ValidateAudience = true,
                ValidAudience = jwtSettings["Audience"],
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                RoleClaimType = ClaimTypes.Role,
                NameClaimType = ClaimTypes.Name
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var principal = context.Principal!;
                    var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
                    if (string.IsNullOrEmpty(userId) ||
                        !Guid.TryParse(principal.FindFirstValue(JwtService.SessionClaim), out var sessionId) ||
                        !await context.HttpContext.RequestServices.GetRequiredService<AuthSessionService>().IsActiveAsync(
                            userId, sessionId, principal.IsInRole("Admin"), context.HttpContext.RequestAborted))
                        context.Fail("Session is not active.");
                }
            };
        });

        services.AddAuthorization(options =>
        {
            options.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
            options.AddPolicy("UserOrAdmin", policy => policy.RequireRole("User", "Admin"));
        });

        return services;
    }
}
