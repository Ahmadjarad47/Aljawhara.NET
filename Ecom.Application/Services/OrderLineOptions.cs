using Ecom.Domain.Entity;

namespace Ecom.Application.Services;

public sealed record ResolvedLine(decimal Price, string OptionsText, string OptionValueIds, IReadOnlyDictionary<int, int> Choices);

// Turns a cart line's { variantId: valueId } choices into the price and option snapshot of an order line.
// The client's price is never an input: the price always comes from the product loaded from the database.
public static class OrderLineOptions
{
    private static readonly IReadOnlyDictionary<int, int> NoChoices = new Dictionary<int, int>();

    // product.Variants must be loaded with their Values.
    public static ResolvedLine Resolve(Product product, IReadOnlyDictionary<int, int>? requested)
    {
        ArgumentNullException.ThrowIfNull(product);

        var picked = new List<(ProductVariant Group, ProductVariantValue Value)>();
        foreach (var (variantId, valueId) in requested ?? NoChoices)
        {
            var group = product.Variants.FirstOrDefault(v => v.Id == variantId)
                ?? throw new OrderOptionUnavailableException(product.Id);
            var liveValues = group.Values.Where(x => !x.IsDeleted).ToList();
            // Only a live group with more than one live value is a real option; any other key is dropped.
            if (group.IsDeleted || liveValues.Count < 2)
                continue;
            var value = liveValues.FirstOrDefault(x => x.Id == valueId)
                ?? throw new OrderOptionUnavailableException(product.Id);
            picked.Add((group, value));
        }

        if (picked.Count == 0)
            return new ResolvedLine(product.newPrice, "", "", NoChoices);

        picked.Sort((a, b) => a.Group.Id.CompareTo(b.Group.Id));
        return new ResolvedLine(
            picked[0].Value.Price,
            string.Join(" · ", picked.Select(p => $"{Prefer(p.Group.NameAr, p.Group.Name)}: {Prefer(p.Value.ValueAr, p.Value.Value)}")),
            string.Join("|", picked.Select(p => $"{p.Group.Id}:{p.Value.Id}")),
            picked.ToDictionary(p => p.Group.Id, p => p.Value.Id));
    }

    public static string DisplayName(string name, string optionsText) =>
        string.IsNullOrEmpty(optionsText) ? name : $"{name} ({optionsText})";

    private static string Prefer(string arabic, string english) =>
        string.IsNullOrWhiteSpace(arabic) ? english : arabic;
}
