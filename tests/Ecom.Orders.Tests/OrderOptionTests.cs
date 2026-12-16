using Ecom.Application.DTOs.Order;

namespace Ecom.Orders.Tests;

public class OrderOptionTests
{
    [Fact]
    public async Task Cod_order_for_plain_product_charges_new_price()
    {
        await using var bed = await OrderTestBed.CreateAsync();
        var product = await bed.AddProductAsync(2.500m, stock: 10);

        await using (var db = bed.NewContext())
            await bed.NewOrderService(db).CreateOrderAsync(OrderTestBed.CodOrder(
                new OrderItemCreateDto { ProductId = product.Id, Quantity = 2 }));

        await using var check = bed.NewContext();
        var item = await check.OrderItems.SingleAsync(TestContext.Current.CancellationToken);
        var order = await check.Orders.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(product.Id, item.ProductId);
        Assert.Equal(2.500m, item.Price);
        Assert.Equal(2, item.Quantity);
        Assert.Equal(5.000m, order.Subtotal);
    }
}
