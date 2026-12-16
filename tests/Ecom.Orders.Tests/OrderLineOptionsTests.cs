using Ecom.Application.Services;
using Ecom.Domain.Entity;

namespace Ecom.Orders.Tests;

// Pure rules for one cart line: no database, products built in memory.
public class OrderLineOptionsTests
{
    private static Product NewProduct(int id, decimal newPrice, params ProductVariant[] groups) =>
        new() { Id = id, Title = "Synthetic", newPrice = newPrice, Variants = [.. groups] };

    private static ProductVariant Group(int id, string nameAr, params ProductVariantValue[] values) =>
        new() { Id = id, Name = nameAr, NameAr = nameAr, Values = [.. values] };

    private static ProductVariantValue Value(int id, string valueAr, decimal price) =>
        new() { Id = id, Value = valueAr, ValueAr = valueAr, Price = price };

    [Fact]
    public void No_groups_returns_new_price()
    {
        var line = OrderLineOptions.Resolve(NewProduct(1, 1.25m), null);

        Assert.Equal(1.25m, line.Price);
        Assert.Equal("", line.OptionsText);
        Assert.Equal("", line.OptionValueIds);
        Assert.Empty(line.Choices);
    }

    [Fact]
    public void Single_value_group_is_ignored()
    {
        var product = NewProduct(1, 6.750m, Group(10, ".", Value(100, ".", 1.000m)));

        var line = OrderLineOptions.Resolve(product, new Dictionary<int, int> { [10] = 100 });

        Assert.Equal(6.750m, line.Price);
        Assert.Equal("", line.OptionsText);
        Assert.Equal("", line.OptionValueIds);
        Assert.Empty(line.Choices);
    }

    [Fact]
    public void Real_group_choice_sets_price_and_text()
    {
        var product = NewProduct(1, 0.250m, Group(62, "القياس", Value(78, "20×30", 0.25m), Value(79, "28×40", 3.75m)));

        var line = OrderLineOptions.Resolve(product, new Dictionary<int, int> { [62] = 79 });

        Assert.Equal(3.75m, line.Price);
        Assert.Equal("القياس: 28×40", line.OptionsText);
        Assert.Equal("62:79", line.OptionValueIds);
        Assert.Equal(79, line.Choices[62]);
    }

    [Fact]
    public void Two_real_groups_use_first_group_price()
    {
        var product = NewProduct(1, 1m,
            Group(9, "اللون", Value(90, "احمر", 7m), Value(91, "اسود", 8m)),
            Group(5, "القياس", Value(50, "صغير", 2m), Value(51, "كبير", 3m)));

        var line = OrderLineOptions.Resolve(product, new Dictionary<int, int> { [9] = 90, [5] = 50 });

        Assert.Equal(2m, line.Price);
        Assert.Equal("القياس: صغير · اللون: احمر", line.OptionsText);
        Assert.Equal("5:50|9:90", line.OptionValueIds);
    }

    [Fact]
    public void Value_from_other_group_throws()
    {
        var product = NewProduct(7, 1m,
            Group(5, "القياس", Value(50, "صغير", 2m), Value(51, "كبير", 3m)),
            Group(9, "اللون", Value(90, "احمر", 7m), Value(91, "اسود", 8m)));

        var error = Assert.Throws<OrderOptionUnavailableException>(() =>
            OrderLineOptions.Resolve(product, new Dictionary<int, int> { [5] = 90 }));

        Assert.Equal(7, error.ProductId);
        Assert.Equal("OPTION_UNAVAILABLE", error.Message);
    }

    [Fact]
    public void Unknown_group_throws()
    {
        var product = NewProduct(7, 1m, Group(5, "القياس", Value(50, "صغير", 2m), Value(51, "كبير", 3m)));

        var error = Assert.Throws<OrderOptionUnavailableException>(() =>
            OrderLineOptions.Resolve(product, new Dictionary<int, int> { [999] = 50 }));

        Assert.Equal(7, error.ProductId);
    }

    [Fact]
    public void Deleted_value_in_real_group_throws()
    {
        var deleted = Value(52, "وسط", 2.5m);
        deleted.IsDeleted = true;
        var product = NewProduct(7, 1m, Group(5, "القياس", Value(50, "صغير", 2m), Value(51, "كبير", 3m), deleted));

        var error = Assert.Throws<OrderOptionUnavailableException>(() =>
            OrderLineOptions.Resolve(product, new Dictionary<int, int> { [5] = 52 }));

        Assert.Equal(7, error.ProductId);
    }

    [Fact]
    public void English_names_fill_empty_arabic()
    {
        var product = NewProduct(1, 1m, new ProductVariant
        {
            Id = 5, Name = "Size", NameAr = "",
            Values =
            [
                new ProductVariantValue { Id = 50, Value = "Small", ValueAr = "", Price = 2m },
                new ProductVariantValue { Id = 51, Value = "Large", ValueAr = "كبير", Price = 3m }
            ]
        });

        Assert.Equal("Size: Small", OrderLineOptions.Resolve(product, new Dictionary<int, int> { [5] = 50 }).OptionsText);
        Assert.Equal("Size: كبير", OrderLineOptions.Resolve(product, new Dictionary<int, int> { [5] = 51 }).OptionsText);
    }

    [Fact]
    public void Display_name_adds_options_in_brackets()
    {
        Assert.Equal("Bag", OrderLineOptions.DisplayName("Bag", ""));
        Assert.Equal("Bag (اللون: احمر)", OrderLineOptions.DisplayName("Bag", "اللون: احمر"));
    }
}
