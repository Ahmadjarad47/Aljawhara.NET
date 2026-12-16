using Ecom.Domain.Entity;

namespace Ecom.Application.Services;

public sealed record ResolvedLine(decimal Price, string OptionsText, string OptionValueIds, IReadOnlyDictionary<int, int> Choices);

// Turns a cart line's { variantId: valueId } choices into the price and option snapshot of an order line.
// The client's price is never an input: the price always comes from the product loaded from the database.
public static class OrderLineOptions
{
    private static readonly IReadOnlyDictionary<int, int> NoChoices = new Dictionary<int, int>();

    // Column length of OrderItems.OptionsText and OrderItems.OptionValueIds.
    private const int SnapshotMaxLength = 500;

    // product.Variants must be loaded with their Values, deleted ones included.
    public static ResolvedLine Resolve(Product product, IReadOnlyDictionary<int, int>? requested)
    {
        ArgumentNullException.ThrowIfNull(product);

        var hasRealGroup = product.Variants.Any(IsReal);
        var picked = new List<(ProductVariant Group, ProductVariantValue Value)>();
        foreach (var (variantId, valueId) in requested ?? NoChoices)
        {
            var group = product.Variants.FirstOrDefault(v => v.Id == variantId);
            if (group == null)
            {
                // Not a group of this product (removed long ago, never existed, or another product's).
                // With nothing to choose on this product the key is harmless; otherwise the choice is wrong.
                if (hasRealGroup)
                    throw new OrderOptionUnavailableException(product.Id);
                continue;
            }
            // Only a live group with more than one live value is a real option; any other key is dropped.
            if (!IsReal(group))
                continue;
            var value = group.Values.FirstOrDefault(x => x.Id == valueId && !x.IsDeleted)
                ?? throw new OrderOptionUnavailableException(product.Id);
            picked.Add((group, value));
        }

        if (picked.Count == 0)
            return new ResolvedLine(product.newPrice, "", "", NoChoices);

        picked.Sort((a, b) => a.Group.Id.CompareTo(b.Group.Id));
        var optionPrice = picked[0].Value.Price;
        return new ResolvedLine(
            // An option without a positive price is never charged as free: the product price applies.
            optionPrice > 0 ? optionPrice : product.newPrice,
            Cut(string.Join(" · ", picked.Select(p => $"{Prefer(p.Group.NameAr, p.Group.Name)}: {Prefer(p.Value.ValueAr, p.Value.Value)}"))),
            Cut(string.Join("|", picked.Select(p => $"{p.Group.Id}:{p.Value.Id}"))),
            picked.ToDictionary(p => p.Group.Id, p => p.Value.Id));
    }

    public static string DisplayName(string name, string optionsText) =>
        string.IsNullOrEmpty(optionsText) ? name : $"{name} ({optionsText})";

    private static string Prefer(string arabic, string english) =>
        string.IsNullOrWhiteSpace(arabic) ? english : arabic;

    private static bool IsReal(ProductVariant group) =>
        !group.IsDeleted && group.Values.Count(x => !x.IsDeleted) > 1;

    private static string Cut(string snapshot) =>
        snapshot.Length <= SnapshotMaxLength ? snapshot : snapshot[..SnapshotMaxLength];
}
