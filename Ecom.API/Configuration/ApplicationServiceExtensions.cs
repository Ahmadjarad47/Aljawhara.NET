using Ecom.Application.Mappings;
using Ecom.Application.Payments;
using Ecom.Application.Services;
using Ecom.Application.Services.Interfaces;
using Ecom.Application.Telegram;
using Ecom.Domain.Interfaces;
using Ecom.Infrastructure.Invoices;
using Ecom.Infrastructure.Services;

namespace Ecom.API.Configuration;

/// <summary>
/// Mapping, the domain services and the outbound integrations they drive
/// (Sadad, Telegram, object storage, mail and invoice rendering).
/// </summary>
public static class ApplicationServiceExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAutoMapper(config => config.AddProfile<MappingProfile>());

        services.AddScoped<ICategoryService, CategoryService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<IShippingService, ShippingService>();
        services.AddScoped<ICouponService, CouponService>();
        services.AddScoped<IAddressService, AddressService>();
        services.AddScoped<IJwtService, JwtService>();
        services.AddScoped<AuthSessionService>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IOtpService, OtpService>();
        services.AddScoped<IAnalyticsService, AnalyticsService>();
        services.AddScoped<IHealthService, HealthService>();
        services.AddScoped<ICarouselService, CarouselService>();
        services.AddScoped<IUserManagerService, UserManagerService>();
        services.AddScoped<ITransactionService, TransactionService>();
        services.AddScoped<ITransactionAnalyticsService, TransactionAnalyticsService>();

        services.AddCatalogImages();
        services.AddMail();
        services.AddTelegramNotifications();
        services.AddSadadPayments(configuration);
        services.AddInvoiceRendering();

        return services;
    }

    private static void AddCatalogImages(this IServiceCollection services)
    {
        services.AddScoped<ICatalogObjectStorage, CloudflareR2Service>();
        services.AddScoped<CatalogImageService>();
        services.AddOptions<CatalogImageOptions>().BindConfiguration("CatalogImages")
            .Validate(options => options.IsValid(), "CatalogImages limits are outside their allowed ranges.")
            .ValidateOnStart();
    }

    private static void AddMail(this IServiceCollection services)
    {
        services.AddScoped<IEmailService, EmailService>();
        services.AddSingleton<ISmtpTransport, SmtpTransport>();
    }

    private static void AddTelegramNotifications(this IServiceCollection services)
    {
        services.AddOptions<TelegramOptions>()
            .BindConfiguration("Telegram")
            .Validate(options => options.IsValid(), "Invalid Telegram settings. Configure BotToken and ChatId when Telegram notifications are enabled.")
            .ValidateOnStart();
        services.AddHttpClient<TelegramOrderNotificationService>(client =>
            {
                client.BaseAddress = new Uri("https://api.telegram.org/");
                client.Timeout = TimeSpan.FromSeconds(60);
            })
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<TelegramOrderNotificationProcessor>();
    }

    private static void AddSadadPayments(this IServiceCollection services, IConfiguration configuration)
    {
        var sadadBaseUrl = configuration["Sadad:BaseUrl"] ?? "https://apisandbox.sadadpay.net";
        services.AddHttpClient("Sadad", client =>
        {
            client.BaseAddress = new Uri(sadadBaseUrl);
        });

        services.AddScoped<ISadadTokenProvider, SadadTokenProvider>();
        services.AddScoped<ISadadInvoiceGateway, SadadInvoiceGateway>();

        // One orchestrator behind three role-specific interfaces, so a caller only sees
        // the part of the payment lifecycle it is allowed to drive.
        services.AddScoped<PaymentOrchestrationService>();
        services.AddScoped<IPaymentOrchestrationService>(sp => sp.GetRequiredService<PaymentOrchestrationService>());
        services.AddScoped<IPaymentFinalizationService>(sp => sp.GetRequiredService<PaymentOrchestrationService>());
        services.AddScoped<ISadadPaymentVerificationService>(sp => sp.GetRequiredService<PaymentOrchestrationService>());
    }

    private static void AddInvoiceRendering(this IServiceCollection services)
    {
        services.AddOptions<InvoicePdfOptions>()
            .BindConfiguration("InvoicePdf")
            .Validate(options => options.IsValid(), "InvoicePdf:BrowserChannel must be chrome, msedge, chromium, or empty.")
            .ValidateOnStart();
        services.AddSingleton<IInvoicePdfRenderer, InvoicePdfRenderer>();
    }
}
