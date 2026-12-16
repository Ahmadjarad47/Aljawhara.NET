namespace Ecom.Application.Services;

// A cart line chose an option value that is not (or no longer) one of the product's real options.
public sealed class OrderOptionUnavailableException(int productId) : ArgumentException("OPTION_UNAVAILABLE")
{
    public int ProductId { get; } = productId;
}
