using Ecom.Application.DTOs.Product;
using Ecom.Domain.Entity;

namespace Ecom.Orders.Tests;

public class ProductVariantSyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ProductUpdateDto UpdateOf(Product product, params ProductVariantUpdateDto[] variants) => new()
    {
        Id = product.Id,
        Title = product.Title,
        TitleAr = product.TitleAr,
        Description = product.Description,
        DescriptionAr = product.DescriptionAr,
        OldPrice = product.oldPrice,
        NewPrice = product.newPrice,
        IsInStock = product.IsInStock,
        TotalInStock = product.TotalInStock,
        SubCategoryId = product.SubCategoryId,
        Variants = [.. variants]
    };

    private static ProductVariantValueUpdateDto Value(int? id, string valueAr, decimal price) =>
        new() { Id = id, Value = valueAr, ValueAr = valueAr, Price = price };

    [Fact]
    public async Task Update_keeps_ids_and_removes_dropped_values()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(2.000m, 10,
            ("اللون", [("احمر", 2.000m), ("اسود", 2.500m), ("اخضر", 3.000m)]));
        var group = product.Variants[0];
        var (red, black, green) = (group.Values[0], group.Values[1], group.Values[2]);
        ProductVariantValue redBefore;
        await using (var before = bed.NewContext())
            redBefore = await before.ProductVariantValues.AsNoTracking().SingleAsync(v => v.Id == red.Id, Ct);

        await using (var db = bed.NewContext())
            await bed.NewProductService(db).UpdateProductAsync(UpdateOf(product, new ProductVariantUpdateDto
            {
                Id = group.Id,
                Name = group.Name,
                NameAr = group.NameAr,
                Values =
                [
                    Value(red.Id, "أحمر غامق", 2.000m),
                    Value(black.Id, "اسود", 2.500m),
                    Value(null, "اصفر", 3.500m)
                ]
            }));

        await using var check = bed.NewContext();
        var groups = await check.ProductVariants.Where(v => v.ProductId == product.Id).ToListAsync(Ct);
        Assert.Equal(group.Id, Assert.Single(groups).Id);

        var values = await check.ProductVariantValues.IgnoreQueryFilters()
            .Where(v => v.ProductVariantId == group.Id).OrderBy(v => v.Id).ToListAsync(Ct);
        Assert.Equal(3, values.Count);

        var savedRed = Assert.Single(values, v => v.Id == red.Id);
        Assert.Equal("أحمر غامق", savedRed.ValueAr);
        Assert.Equal("أحمر غامق", savedRed.Value);
        // Updated in place: the row's creation record survives the save.
        Assert.Equal(redBefore.CreatedAt, savedRed.CreatedAt);
        Assert.Equal(redBefore.CreatedBy, savedRed.CreatedBy);
        Assert.Equal("اسود", Assert.Single(values, v => v.Id == black.Id).ValueAr);
        Assert.DoesNotContain(values, v => v.Id == green.Id);
        Assert.False(await check.ProductVariantValues.IgnoreQueryFilters().AnyAsync(v => v.Id == green.Id, Ct));

        var yellow = Assert.Single(values, v => v.ValueAr == "اصفر");
        Assert.True(yellow.Id > green.Id);
        Assert.Equal(3.500m, yellow.Price);
    }

    [Fact]
    public async Task Dropping_a_group_deletes_it_and_its_values_and_keeps_the_other_group()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(2.000m, 10,
            ("اللون", [("احمر", 2.000m), ("اسود", 2.500m)]),
            ("المقاس", [("صغير", 2.000m), ("كبير", 3.000m)]));
        var (colour, size) = (product.Variants[0], product.Variants[1]);

        await using (var db = bed.NewContext())
            await bed.NewProductService(db).UpdateProductAsync(UpdateOf(product, new ProductVariantUpdateDto
            {
                Id = colour.Id,
                Name = colour.Name,
                NameAr = colour.NameAr,
                Values = [Value(colour.Values[0].Id, "احمر", 2.000m), Value(colour.Values[1].Id, "اسود", 2.500m)]
            }));

        await using var check = bed.NewContext();
        Assert.False(await check.ProductVariants.IgnoreQueryFilters().AnyAsync(v => v.Id == size.Id, Ct));
        var droppedValueIds = size.Values.Select(v => v.Id).ToList();
        Assert.False(await check.ProductVariantValues.IgnoreQueryFilters()
            .AnyAsync(v => droppedValueIds.Contains(v.Id) || v.ProductVariantId == size.Id, Ct));

        var kept = Assert.Single(await check.ProductVariants.Include(v => v.Values)
            .Where(v => v.ProductId == product.Id).ToListAsync(Ct));
        Assert.Equal(colour.Id, kept.Id);
        Assert.Equal(colour.Values.Select(v => v.Id).Order(), kept.Values.Select(v => v.Id).Order());
    }

    [Fact]
    public async Task Id_of_another_products_option_is_added_as_new_and_other_product_untouched()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(2.000m, 10, ("اللون", [("احمر", 2.000m), ("اسود", 2.500m)]));
        var other = await bed.AddProductAsync(5.000m, 10, ("المقاس", [("صغير", 5.000m), ("كبير", 6.000m)]));
        var group = product.Variants[0];
        var otherGroup = other.Variants[0];
        var otherValue = otherGroup.Values[0];

        await using (var db = bed.NewContext())
            await bed.NewProductService(db).UpdateProductAsync(UpdateOf(product,
                new ProductVariantUpdateDto
                {
                    Id = group.Id,
                    Name = group.Name,
                    NameAr = group.NameAr,
                    Values =
                    [
                        Value(group.Values[0].Id, "احمر", 2.000m),
                        Value(group.Values[1].Id, "اسود", 2.500m),
                        Value(otherValue.Id, "مسروق", 9.000m)
                    ]
                },
                new ProductVariantUpdateDto
                {
                    Id = otherGroup.Id,
                    Name = "Stolen",
                    NameAr = "مسروقة",
                    Values = [Value(otherGroup.Values[1].Id, "مسروق", 9.000m), Value(null, "جديد", 4.000m)]
                }));

        await using var check = bed.NewContext();

        // The other product's group and values are exactly as they were.
        var otherGroups = await check.ProductVariants.Include(v => v.Values)
            .Where(v => v.ProductId == other.Id).ToListAsync(Ct);
        var savedOtherGroup = Assert.Single(otherGroups);
        Assert.Equal(otherGroup.Id, savedOtherGroup.Id);
        Assert.Equal("المقاس", savedOtherGroup.NameAr);
        Assert.Equal(
            [(otherGroup.Values[0].Id, "صغير", 5.000m), (otherGroup.Values[1].Id, "كبير", 6.000m)],
            savedOtherGroup.Values.OrderBy(v => v.Id).Select(v => (v.Id, v.ValueAr, v.Price)).ToArray());

        // This product got the foreign ids as brand-new rows.
        var groups = await check.ProductVariants.Include(v => v.Values)
            .Where(v => v.ProductId == product.Id).OrderBy(v => v.Id).ToListAsync(Ct);
        Assert.Equal(2, groups.Count);
        Assert.Equal(group.Id, groups[0].Id);
        Assert.Equal(3, groups[0].Values.Count);
        var added = Assert.Single(groups[0].Values, v => v.ValueAr == "مسروق");
        Assert.NotEqual(otherValue.Id, added.Id);

        var newGroup = groups[1];
        Assert.NotEqual(otherGroup.Id, newGroup.Id);
        Assert.Equal("مسروقة", newGroup.NameAr);
        Assert.Equal(["جديد", "مسروق"], newGroup.Values.Select(v => v.ValueAr).Order().ToArray());
        Assert.DoesNotContain(newGroup.Values, v => v.Id == otherGroup.Values[1].Id);
    }
}
