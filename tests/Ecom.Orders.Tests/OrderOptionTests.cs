using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ecom.Application.DTOs.Order;
using Ecom.Application.Payments;
using Ecom.Application.Services;
using Ecom.Domain.Entity;
using Ecom.Infrastructure.Data;

namespace Ecom.Orders.Tests;

public class OrderOptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OrderItemCreateDto Line(Product product, int quantity, params (ProductVariant Group, int ValueIndex)[] choices) => new()
    {
        ProductId = product.Id,
        Quantity = quantity,
        SelectedVariants = choices.Length == 0 ? null : choices.ToDictionary(c => c.Group.Id, c => c.Group.Values[c.ValueIndex].Id)
    };

    private static async Task<Product> ColourProductAsync(OrderTestBed bed, int stock) =>
        await bed.AddProductAsync(2.000m, stock, ("اللون", [("احمر", 2.000m), ("اسود", 2.500m)]));

    [Fact]
    public async Task Cod_order_for_plain_product_charges_new_price()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(2.500m, stock: 10);

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(
                new OrderItemCreateDto { ProductId = product.Id, Quantity = 2 }));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        var order = await check.Orders.SingleAsync(Ct);
        Assert.Equal(product.Id, item.ProductId);
        Assert.Equal(2.500m, item.Price);
        Assert.Equal(2, item.Quantity);
        Assert.Equal(5.000m, order.Subtotal);
    }

    [Fact]
    public async Task Option_price_is_charged_not_client_price()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(0.250m, 10, ("القياس", [("20×30", 0.250m), ("28×40", 3.750m)]));
        var sizes = product.Variants[0];
        var line = Line(product, 1, (sizes, 1));
        line.Price = 0.001m;

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(line));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        Assert.Equal(3.750m, item.Price);
        Assert.Equal(product.Title, item.Name);
        Assert.Equal("القياس: 28×40", item.OptionsText);
        Assert.Equal($"{sizes.Id}:{sizes.Values[1].Id}", item.OptionValueIds);
        Assert.Equal(3.750m, (await check.Orders.SingleAsync(Ct)).Subtotal);
    }

    [Fact]
    public async Task Two_colours_make_two_lines_and_one_reservation()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await ColourProductAsync(bed, stock: 10);
        var colours = product.Variants[0];

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(
                Line(product, 3, (colours, 0)), Line(product, 1, (colours, 1))));

        await using var check = bed.NewContext();
        var items = await check.OrderItems.OrderBy(i => i.OptionValueIds).ToListAsync(Ct);
        Assert.Equal(2, items.Count);
        Assert.Equal(("اللون: احمر", 3, 2.000m), (items[0].OptionsText, items[0].Quantity, items[0].Price));
        Assert.Equal(("اللون: اسود", 1, 2.500m), (items[1].OptionsText, items[1].Quantity, items[1].Price));
        var reservation = await check.InventoryReservations.SingleAsync(Ct);
        Assert.Equal(product.Id, reservation.ProductId);
        Assert.Equal(4, reservation.Quantity);
        Assert.Equal(6, (await check.Products.SingleAsync(p => p.Id == product.Id, Ct)).TotalInStock);
        Assert.Equal(8.500m, (await check.Orders.SingleAsync(Ct)).Subtotal);
    }

    [Fact]
    public async Task Same_choice_on_two_lines_merges()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await ColourProductAsync(bed, stock: 10);
        var colours = product.Variants[0];

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(
                Line(product, 2, (colours, 0)), Line(product, 1, (colours, 0))));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        Assert.Equal(3, item.Quantity);
        Assert.Equal("اللون: احمر", item.OptionsText);
        Assert.Equal(3, (await check.InventoryReservations.SingleAsync(Ct)).Quantity);
    }

    [Fact]
    public async Task Line_without_choice_is_charged_product_price()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(1.500m, 10, ("القياس", [("صغير", 2.000m), ("كبير", 3.000m)]));

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 2)));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        Assert.Equal(1.500m, item.Price);
        Assert.Equal("", item.OptionsText);
        Assert.Equal("", item.OptionValueIds);
    }

    [Fact]
    public async Task Choice_for_deleted_group_of_same_product_is_ignored()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(1.500m, 10, ("القياس", [("صغير", 2.000m), ("كبير", 3.000m)]));
        var sizes = product.Variants[0];
        await using (var db = bed.NewContext())
            await db.Set<ProductVariant>().Where(v => v.Id == sizes.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsDeleted, true), Ct);

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 1, (sizes, 1))));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        Assert.Equal(1.500m, item.Price);
        Assert.Equal("", item.OptionsText);
        Assert.Equal("", item.OptionValueIds);
    }

    [Fact]
    public async Task Stock_is_checked_on_the_product_total()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await ColourProductAsync(bed, stock: 3);
        var colours = product.Variants[0];

        await using (var db = bed.NewContext())
            await Assert.ThrowsAsync<ArgumentException>(() => bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(
                Line(product, 2, (colours, 0)), Line(product, 2, (colours, 1)))));

        await using var check = bed.NewContext();
        Assert.Equal(0, await check.Orders.CountAsync(Ct));
        Assert.Equal(3, (await check.Products.SingleAsync(p => p.Id == product.Id, Ct)).TotalInStock);
    }

    [Fact]
    public async Task Bad_choice_is_rejected_with_product_id()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await ColourProductAsync(bed, stock: 10);
        var other = await bed.AddProductAsync(1.000m, 10, ("القياس", [("صغير", 2.000m), ("كبير", 3.000m)]));
        var foreignGroup = other.Variants[0];

        await using (var db = bed.NewContext())
        {
            var error = await Assert.ThrowsAsync<OrderOptionUnavailableException>(() => bed.NewOrderService(db).CreateOrderAsync(
                OrderTestBed.CodOrder(Line(product, 1, (foreignGroup, 0)))));
            Assert.Equal(product.Id, error.ProductId);
            Assert.Equal("OPTION_UNAVAILABLE", error.Message);
        }

        await using var check = bed.NewContext();
        Assert.Equal(0, await check.Orders.CountAsync(Ct));
    }

    [Fact]
    public void Choices_bind_from_json_string_keys()
    {
        var dto = JsonSerializer.Deserialize<OrderItemCreateDto>(
            "{\"productId\":1,\"quantity\":1,\"selectedVariants\":{\"62\":79}}",
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(dto?.SelectedVariants);
        Assert.Equal(79, dto.SelectedVariants[62]);
    }

    [Fact]
    public void Request_hash_without_choices_matches_pre_options_hash()
    {
        var dto = OrderTestBed.CodOrder(
            new OrderItemCreateDto { ProductId = 7, Quantity = 2 },
            new OrderItemCreateDto { ProductId = 3, Quantity = 1, SelectedVariants = [] },
            new OrderItemCreateDto { ProductId = 7, Quantity = 1 });
        dto.CouponCode = " save10 ";

        // The canonical form exactly as the server built it before option choices existed.
        var preOptions = new
        {
            User = "user-1",
            Method = (int)dto.PaymentMethod,
            Coupon = dto.CouponCode?.Trim().ToUpperInvariant(),
            Items = dto.Items.GroupBy(i => i.ProductId).Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity) }).OrderBy(i => i.ProductId),
            Shipping = dto.ShippingAddress
        };
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(preOptions))));

        Assert.Equal(expected, OrderService.ComputeCheckoutRequestHash(dto, "user-1"));

        dto.Items[0].SelectedVariants = new Dictionary<int, int> { [62] = 79 };
        Assert.NotEqual(expected, OrderService.ComputeCheckoutRequestHash(dto, "user-1"));
    }

    [Fact]
    public async Task Request_hash_changes_with_choice()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await ColourProductAsync(bed, stock: 10);
        var colours = product.Variants[0];
        const string key = "synthetic-checkout-key";

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 1, (colours, 0))), idempotencyKey: key);

        // Same key and same choice: the existing order is returned, nothing new is created.
        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 1, (colours, 0))), idempotencyKey: key);

        // Same key with another choice is a different checkout payload.
        await using (var db = bed.NewContext())
            await Assert.ThrowsAsync<IdempotencyConflictException>(() => bed.NewOrderService(db).CreateOrderAsync(
                OrderTestBed.CodOrder(Line(product, 1, (colours, 1))), idempotencyKey: key));

        await using var check = bed.NewContext();
        Assert.Equal(1, await check.Orders.CountAsync(Ct));
        Assert.Equal("اللون: احمر", (await check.OrderItems.SingleAsync(Ct)).OptionsText);
    }

    [Fact]
    public async Task Deleted_value_in_real_group_is_rejected()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(1.000m, 10, ("اللون", [("احمر", 2.000m), ("اسود", 2.500m), ("ابيض", 3.000m)]));
        var colours = product.Variants[0];
        var deletedId = colours.Values[2].Id;
        await using (var db = bed.NewContext())
            await db.Set<ProductVariantValue>().Where(v => v.Id == deletedId)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsDeleted, true), Ct);

        await using (var db = bed.NewContext())
        {
            var error = await Assert.ThrowsAsync<OrderOptionUnavailableException>(() => bed.NewOrderService(db).CreateOrderAsync(
                OrderTestBed.CodOrder(Line(product, 1, (colours, 2)))));
            Assert.Equal(product.Id, error.ProductId);
        }

        await using var check = bed.NewContext();
        Assert.Equal(0, await check.Orders.CountAsync(Ct));
    }

    [Fact]
    public async Task Two_value_group_with_one_deleted_is_not_real()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(1.500m, 10, ("القياس", [("صغير", 2.000m), ("كبير", 3.000m)]));
        var sizes = product.Variants[0];
        var deletedId = sizes.Values[0].Id;
        await using (var db = bed.NewContext())
            await db.Set<ProductVariantValue>().Where(v => v.Id == deletedId)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsDeleted, true), Ct);

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 1, (sizes, 1))));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        Assert.Equal(1.500m, item.Price);
        Assert.Equal("", item.OptionsText);
    }

    [Fact]
    public async Task Single_value_group_is_charged_product_price()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(6.750m, 10, (".", [(".", 1.000m)]));
        var dot = product.Variants[0];

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 1, (dot, 0))));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(Ct);
        Assert.Equal(6.750m, item.Price);
        Assert.Equal("", item.OptionsText);
        Assert.Equal("", item.OptionValueIds);
    }

    [Fact]
    public async Task Order_dto_carries_options_text()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await ColourProductAsync(bed, stock: 10);
        var colours = product.Variants[0];

        int orderId;
        await using (var db = bed.NewContext())
            orderId = (await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(Line(product, 1, (colours, 0))))).OrderId;

        await using var read = bed.NewContext();
        var order = await bed.NewOrderService(read).GetOrderByIdAsync(orderId);
        Assert.NotNull(order);
        Assert.Equal("اللون: احمر", order.Items[0].OptionsText);
    }

    [Fact]
    public async Task Migration_adds_only_the_two_columns()
    {
        var connectionString = PostgresTestDatabase.ConnectionString($"EcomMigrate_{Guid.NewGuid():N}");
        await using var db = new EcomDbContext(new DbContextOptionsBuilder<EcomDbContext>().UseNpgsql(connectionString).Options);
        try
        {
            // MigrateAsync, not EnsureCreated: this is the schema production gets.
            await db.Database.MigrateAsync(Ct);

            var columns = await db.Database.SqlQueryRaw<string>(
                    """
                    select column_name || ':' || data_type || ':' || coalesce(character_maximum_length::text, '') || ':' || is_nullable as "Value"
                    from information_schema.columns
                    where table_schema = 'public' and table_name = 'OrderItems' and column_name in ('OptionsText', 'OptionValueIds')
                    """)
                .ToListAsync(Ct);
            Assert.Equal(["OptionValueIds:character varying:500:NO", "OptionsText:character varying:500:NO"],
                columns.Order(StringComparer.Ordinal));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(Ct);
        }
    }
}
