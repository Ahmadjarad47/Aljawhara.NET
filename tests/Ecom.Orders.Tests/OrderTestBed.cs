using System.Reflection;
using AutoMapper;
using Ecom.Application.DTOs.Order;
using Ecom.Application.Mappings;
using Ecom.Application.Services;
using Ecom.Application.Services.Interfaces;
using Ecom.Domain.constant;
using Ecom.Domain.Entity;
using Ecom.Infrastructure.Data;
using Ecom.Infrastructure.UnitOfWork;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ecom.Orders.Tests;

// One uniquely named PostgreSQL database per test, with a category and subcategory seeded for products.
public sealed class OrderTestBed : IAsyncDisposable
{
    private static readonly IConfiguration TestConfiguration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            // Test-only key: guest checkout derives its access token from it when an idempotency key is sent.
            ["CheckoutSecurity:GuestTokenDerivationKey"] = "order-tests-guest-token-derivation-key-0123456789"
        })
        .Build();

    private readonly string _connectionString;
    private int _subCategoryId;

    private OrderTestBed(string databaseName) =>
        _connectionString = PostgresTestDatabase.ConnectionString(databaseName);

    public static async Task<OrderTestBed> CreateAsync()
    {
        var bed = new OrderTestBed($"EcomOrders_{Guid.NewGuid():N}");
        await using var db = bed.NewContext();
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var category = new Category { Name = $"Synthetic Category {Guid.NewGuid():N}", NameAr = "اختبار" };
        var subCategory = new SubCategory { Name = $"Synthetic Subcategory {Guid.NewGuid():N}", NameAr = "اختبار", Category = category };
        db.AddRange(category, subCategory);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        bed._subCategoryId = subCategory.Id;
        return bed;
    }

    public EcomDbContext NewContext() =>
        new(new DbContextOptionsBuilder<EcomDbContext>().UseNpgsql(_connectionString).Options);

    public async Task<Product> AddProductAsync(decimal newPrice, int stock, params (string NameAr, (string ValueAr, decimal Price)[] Values)[] groups)
    {
        var product = new Product
        {
            Title = $"Synthetic Product {Guid.NewGuid():N}",
            TitleAr = "اختبار",
            Description = "Synthetic",
            DescriptionAr = "اختبار",
            SubCategoryId = _subCategoryId,
            oldPrice = newPrice + 1m,
            newPrice = newPrice,
            TotalInStock = stock,
            IsInStock = stock > 0,
            // English names mirror the Arabic ones.
            Variants = groups.Select(g => new ProductVariant
            {
                Name = g.NameAr,
                NameAr = g.NameAr,
                Values = g.Values.Select(v => new ProductVariantValue { Value = v.ValueAr, ValueAr = v.ValueAr, Price = v.Price }).ToList()
            }).ToList()
        };

        await using var db = NewContext();
        db.Products.Add(product);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return product;
    }

    public OrderService NewOrderService(EcomDbContext db)
    {
        var uow = new UnitOfWork(db, new MemoryCache(new MemoryCacheOptions()));
        var mapper = TestMapper.Create();
        // ProductService is only used for ReduceProductStockAsync and UpdateProductAsync,
        // which touch neither catalog images nor users.
        var products = new ProductService(uow, mapper, null!, null!);
        var transactions = InterfaceStub.Create<ITransactionService>((method, _) =>
            throw new InvalidOperationException($"Unexpected transaction service call: {method.Name}"));
        return new OrderService(uow, mapper, new CouponService(uow, mapper), products, transactions, new ShippingService(db), TestConfiguration);
    }

    // Same constructor arguments as in NewOrderService: UpdateProductAsync touches neither catalog images nor users.
    public ProductService NewProductService(EcomDbContext db) =>
        new(new UnitOfWork(db, new MemoryCache(new MemoryCacheOptions())), TestMapper.Create(), null!, null!);

    public static OrderCreateDto CodOrder(params OrderItemCreateDto[] items) => new()
    {
        Items = [.. items],
        PaymentMethod = PaymentMethod.Cod,
        ShippingAddress = new ShippingAddressCreateDto
        {
            FullName = "Synthetic Guest",
            Phone = "+96550000000",
            Street = "Synthetic Street",
            City = "Salmiya",
            State = "Hawalli",
            Country = "Kuwait"
        }
    };

    public async ValueTask DisposeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
    }
}

internal class InterfaceStub : DispatchProxy
{
    public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;

    public static T Create<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var instance = DispatchProxy.Create<T, InterfaceStub>();
        ((InterfaceStub)(object)instance).Handler = handler;
        return instance;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        Handler(targetMethod!, args);
}

internal static class TestMapper
{
    public static IMapper Create() =>
        new MapperConfiguration(config => config.AddProfile<MappingProfile>(), NullLoggerFactory.Instance).CreateMapper();
}
