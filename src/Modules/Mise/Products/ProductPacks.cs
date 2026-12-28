using Mise.Contracts.Plans.V1;

namespace Mise.Server.Products;

/// <summary>How many packs cover what the week's meals need. Pure.</summary>
public static class ProductPacks
{
    /// <summary>An Australian tablespoon, in mL. Everyone else's is 15.</summary>
    public const decimal Australian = 20m;

    /// <summary>The tablespoon the home measures with, from its setting's value.</summary>
    public static decimal Tablespoon(string chosen) => decimal.Parse(chosen, System.Globalization.CultureInfo.InvariantCulture);

    // Australian metric spoons and cup.
    private static readonly Dictionary<string, (string Base, decimal Factor)> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mg"] = ("g", 0.001m), ["g"] = ("g", 1m), ["kg"] = ("g", 1000m),
        ["ml"] = ("ml", 1m), ["l"] = ("ml", 1000m), ["tsp"] = ("ml", 5m), ["tbsp"] = ("ml", Australian), ["cup"] = ("ml", 250m),
        [""] = ("", 1m),
    };

    // "2 cans" is two packs, whatever each one holds.
    private static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase)
    {
        "can", "tin", "jar", "packet", "pack", "bottle", "bag", "box", "carton", "tub",
    };

    /// <summary>Whole packs, rounded up after adding up; 0 when the amounts and the pack size can't be compared.</summary>
    public static int Needed(IReadOnlyList<Amount> amounts, decimal? packQuantity, string packUnit, decimal tablespoon = Australian)
    {
        if (amounts.Count == 0) return 0;
        var packs = 0m;
        foreach (var amount in amounts)
        {
            var quantity = (decimal)amount.Quantity;
            if (Containers.Contains(amount.Unit) || Containers.Contains(amount.Unit.TrimEnd('s')))
            {
                packs += quantity;
            }
            else if (packQuantity is > 0 and var pack && Units.TryGetValue(amount.Unit, out var need) && Units.TryGetValue(packUnit, out var holds)
                     && need.Base == holds.Base)
            {
                packs += quantity * (amount.Unit.Equals("tbsp", StringComparison.OrdinalIgnoreCase) ? tablespoon : need.Factor) / (pack * holds.Factor);
            }
            else
            {
                return 0;
            }
        }

        // Amounts are rounded to 3 places when shown: don't buy another pack for the rounding.
        return (int)Math.Min(Math.Ceiling(packs - 0.0005m), 999);
    }
}
