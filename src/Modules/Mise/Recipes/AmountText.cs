using System.Globalization;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Recipes;

/// <summary>
/// An amount as a cook reads it: "1.13 kg", "4½ tbsp", "4 cups" but "1 cup" and "½ cup". Every screen's amounts, the shopping list's and
/// those inside a step's words come from here, and <c>js/cook-calc.js</c> has a copy. Stored units aren't changed. Pure.
/// </summary>
public static class AmountText
{
    /// <summary>The least a scaled amount can be: what's stored keeps four decimals, and an amount never scales away to nothing.</summary>
    private const double Least = 0.0001;

    // One of it → several. Measures written short (g, kg, ml, l, tsp, tbsp, oz, lb) never change.
    private static readonly Dictionary<string, string> Several = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cup"] = "cups", ["clove"] = "cloves", ["can"] = "cans", ["tin"] = "tins", ["pinch"] = "pinches", ["bunch"] = "bunches", ["slice"] = "slices",
        ["sprig"] = "sprigs", ["handful"] = "handfuls", ["packet"] = "packets", ["sachet"] = "sachets", ["stalk"] = "stalks", ["sheet"] = "sheets",
        ["piece"] = "pieces", ["stick"] = "sticks", ["head"] = "heads", ["bulb"] = "bulbs", ["fillet"] = "fillets", ["rasher"] = "rashers",
        ["knob"] = "knobs", ["dash"] = "dashes", ["drop"] = "drops", ["jar"] = "jars", ["bottle"] = "bottles", ["box"] = "boxes", ["bag"] = "bags",
        ["leaf"] = "leaves", ["loaf"] = "loaves", ["punnet"] = "punnets", ["scoop"] = "scoops",
    };

    private static readonly Dictionary<string, string> One = Several.ToDictionary(u => u.Value, u => u.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>"4 cups", "½ cup", "1.13 kg" (from 1125 g), "2" with no unit; "" for nothing.</summary>
    public static string Of(double quantity, string? unit)
    {
        var u = (unit ?? "").Trim();
        if (u == "g" && quantity >= 1000) return $"{(quantity / 1000).ToString("0.##", CultureInfo.InvariantCulture)} kg";
        if (u == "ml" && quantity >= 1000) return $"{(quantity / 1000).ToString("0.##", CultureInfo.InvariantCulture)} L";
        var q = QuantityFormatter.Format(quantity);
        return u.Length == 0 || q.Length == 0 ? q : $"{q} {Unit(quantity, u)}";
    }

    /// <summary>The unit as it's said with that many: "cups" with 1½, "cup" with ½ or 1. One we don't count by stays as it is.</summary>
    public static string Unit(double quantity, string unit)
    {
        var single = quantity < 1 || QuantityFormatter.Format(quantity) == "1";
        return (single ? One : Several).GetValueOrDefault(unit, unit);
    }

    /// <summary>The amount the line gives first: "3 g". "" when it has none.</summary>
    public static string First(Ingredient line) => line.HasQuantity ? Of(line.Quantity, line.Unit) : "";

    /// <summary>The same measured the other way, "1 tsp", or "".</summary>
    public static string Second(Ingredient line) => line.HasQuantity && line.HasSecondQuantity ? Of(line.SecondQuantity, line.SecondUnit) : "";

    /// <summary>"3 g · 1 tsp".</summary>
    public static string Both(Ingredient line) => Second(line) is { Length: > 0 } second ? $"{First(line)} · {second}" : First(line);

    /// <summary>For the middle of a sentence: "3 g (1 tsp)".</summary>
    public static string InWords(Ingredient line) => Second(line) is { Length: > 0 } second ? $"{First(line)} ({second})" : First(line);

    /// <summary>A copy of the line for <paramref name="scale"/> times as much, both its amounts.</summary>
    public static Ingredient Scaled(Ingredient source, double scale)
    {
        var line = source.Clone();
        if (line.HasQuantity) line.Quantity = Times(line.Quantity, scale);
        if (line.HasSecondQuantity) line.SecondQuantity = Times(line.SecondQuantity, scale);
        return line;
    }

    private static double Times(double quantity, double scale) =>
        quantity > 0 && scale > 0 ? Math.Max(Least, (double)Math.Round(Math.Round((decimal)(quantity * scale), 10), 4, MidpointRounding.AwayFromZero)) : quantity;
}
