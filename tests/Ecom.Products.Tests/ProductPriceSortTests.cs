using Ecom.Domain.Entity;
using Ecom.Infrastructure.Data;
using Ecom.Infrastructure.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace Ecom.Products.Tests;

public class ProductPriceSortTests : IAsyncLifetime
{
    // Inserted in this order, so Id order is unrelated to price order; four products share 3.000.
    private static readonly decimal[] SeedPrices = [5m, 1.5m, 3m, 3m, 10m, 3m, 0.75m, 7.25m, 3m, 12m];

    private readonly string _databaseName = $"EcomProducts_{Guid.NewGuid():N}";
    private string ConnectionString => PostgresTestDatabase.ConnectionString(_databaseName);
    private List<(int Id, decimal Price)> _active = [];

    public async ValueTask InitializeAsync()
    {
        await using (var context = CreateContext())
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        _active = await SeedProductsAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("priceAsc")]
    [InlineData("priceasc")]
    [InlineData("PRICEASC")]
    public async Task PriceAsc_orders_by_new_price_ascending_with_id_tie_break(string sortBy)
    {
        var products = await GetPageAsync(sortBy, pageNumber: 1, pageSize: 100);

        var expected = _active.OrderBy(p => p.Price).ThenByDescending(p => p.Id).Select(p => p.Id).ToList();
        Assert.Equal(expected, products.Select(p => p.Id).ToList());
        Assert.True(products.Zip(products.Skip(1)).All(pair => pair.First.newPrice <= pair.Second.newPrice));
    }

    [Theory]
    [InlineData("priceDesc")]
    [InlineData("pricedesc")]
    [InlineData("PRICEDESC")]
    public async Task PriceDesc_orders_by_new_price_descending_with_id_tie_break(string sortBy)
    {
        var products = await GetPageAsync(sortBy, pageNumber: 1, pageSize: 100);

        var expected = _active.OrderByDescending(p => p.Price).ThenByDescending(p => p.Id).Select(p => p.Id).ToList();
        Assert.Equal(expected, products.Select(p => p.Id).ToList());
        Assert.True(products.Zip(products.Skip(1)).All(pair => pair.First.newPrice >= pair.Second.newPrice));
    }

    [Theory]
    [InlineData("priceAsc")]
    [InlineData("priceDesc")]
    public async Task Price_sort_pages_are_stable_and_cover_every_product_once(string sortBy)
    {
        // Page size 3 makes the four equal-priced products straddle a page boundary.
        var unpaged = (await GetPageAsync(sortBy, pageNumber: 1, pageSize: 100)).Select(p => p.Id).ToList();

        var paged = new List<int>();
        for (var page = 1; page <= (unpaged.Count + 2) / 3; page++)
        {
            var (products, totalCount) = await QueryAsync(sortBy, page, pageSize: 3);
            Assert.Equal(_active.Count, totalCount);
            paged.AddRange(products.Select(p => p.Id));
        }

        Assert.Equal(unpaged, paged);
        Assert.Equal(_active.Count, paged.Distinct().Count());

        // Repeating a page that splits the tie gives the same products in the same order.
        var first = (await GetPageAsync(sortBy, pageNumber: 2, pageSize: 3)).Select(p => p.Id).ToList();
        var second = (await GetPageAsync(sortBy, pageNumber: 2, pageSize: 3)).Select(p => p.Id).ToList();
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Price_sort_respects_price_range_filter()
    {
        var (products, totalCount) = await QueryAsync("priceAsc", 1, 100, minPrice: 1.5m, maxPrice: 7.25m);

        var expected = _active.Where(p => p.Price is >= 1.5m and <= 7.25m)
            .OrderBy(p => p.Price).ThenByDescending(p => p.Id).Select(p => p.Id).ToList();
        Assert.Equal(expected, products.Select(p => p.Id).ToList());
        Assert.Equal(expected.Count, totalCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("price")]
    public async Task Unknown_or_missing_sort_still_falls_back_to_id_descending(string? sortBy)
    {
        var products = await GetPageAsync(sortBy, pageNumber: 1, pageSize: 100);

        Assert.Equal(_active.Select(p => p.Id).OrderByDescending(id => id).ToList(), products.Select(p => p.Id).ToList());
    }

    private async Task<IReadOnlyList<Product>> GetPageAsync(string? sortBy, int pageNumber, int pageSize)
        => (await QueryAsync(sortBy, pageNumber, pageSize)).Products;

    private async Task<(IReadOnlyList<Product> Products, int TotalCount)> QueryAsync(
        string? sortBy, int pageNumber, int pageSize, decimal? minPrice = null, decimal? maxPrice = null)
    {
        await using var context = CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var repository = new ProductRepository(context, cache);
        return await repository.GetProductsWithFiltersAsync(
            minPrice: minPrice, maxPrice: maxPrice, sortBy: sortBy,
            pageNumber: pageNumber, pageSize: pageSize, includeDetails: false);
    }

    private EcomDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<EcomDbContext>()
            .UseNpgsql(ConnectionString)
            .EnableSensitiveDataLogging(false)
            .Options;
        return new EcomDbContext(options);
    }

    private async Task<List<(int Id, decimal Price)>> SeedProductsAsync()
    {
        await using var context = CreateContext();
        var category = new Category { Name = $"Synthetic Category {Guid.NewGuid():N}", NameAr = "اختبار" };
        var subCategory = new SubCategory { Name = $"Synthetic Subcategory {Guid.NewGuid():N}", NameAr = "اختبار", Category = category };
        context.AddRange(category, subCategory);

        var products = new List<Product>();
        foreach (var price in SeedPrices)
        {
            var product = NewProduct(subCategory, price);
            context.Add(product);
            // Save one at a time so Ids follow insertion order rather than batch order.
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            products.Add(product);
        }

        // Inactive products are never listed, whatever the sort.
        var inactive = NewProduct(subCategory, 2m);
        inactive.IsActive = false;
        context.Add(inactive);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return products.Select(p => (p.Id, p.newPrice)).ToList();
    }

    private static Product NewProduct(SubCategory subCategory, decimal price) => new()
    {
        Title = $"Synthetic Product {Guid.NewGuid():N}",
        TitleAr = "اختبار",
        Description = "Synthetic",
        DescriptionAr = "اختبار",
        subCategory = subCategory,
        oldPrice = price + 1m,
        newPrice = price,
        TotalInStock = 1,
        IsInStock = true
    };
}
