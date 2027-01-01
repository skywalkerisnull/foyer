using System.Globalization;
using Mise.Contracts.Cooking.V1;
using Mise.Server.Cooking;

namespace Mise.Server.Plans;

/// <summary>
/// A planned roast's weight and doneness (<c>MealEntry.weight_grams</c>, <c>doneness</c>): kept on the meal so cooking it can
/// work back from its serve time before anyone opens the start sheet. The same range as the start sheet and <c>GetCookPlan</c>.
/// </summary>
public static class MealRoasts
{
    public const int MinGrams = 100;
    public const int MaxGrams = 15000;

    public const string WeightProblem = "Weigh it between 0.1 and 15 kg.";
    public const string NoWeight = "Only a recipe with a roast guide or a per-kg step has a weight.";

    /// <summary>Whether <paramref name="grams"/> is a weight to keep (0 is "not set", and fine too).</summary>
    public static bool IsWeight(int grams) => grams is >= MinGrams and <= MaxGrams;

    /// <summary>
    /// "2.6", "2,6", "2.6 kg", " 2.6KG " → 2600, and so are "2600 g", "2,600g" and, as nobody roasts 2600 kg, "2600"; null when it isn't a
    /// weight between 100 g and 15 kg. <c>js/cook-calc.js</c> has a copy.
    /// </summary>
    public static int? ParseKg(string? text)
    {
        var t = (text ?? "").Trim();
        var kilos = t.EndsWith("kg", StringComparison.OrdinalIgnoreCase);
        var inGrams = !kilos && t.EndsWith("g", StringComparison.OrdinalIgnoreCase);
        if (kilos) t = t[..^2].TrimEnd();
        else if (inGrams) t = t[..^1].TrimEnd();
        // In grams a comma is between the thousands.
        if (inGrams && t.Length > 4 && t[^4] == ',') t = t.Remove(t.Length - 4, 1);
        t = t.Replace(',', '.');
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) || double.IsNaN(amount) || double.IsInfinity(amount)) return null;
        var grams = Math.Round(inGrams || (!kilos && amount >= MinGrams) ? amount : amount * 1000, MidpointRounding.AwayFromZero);
        return grams is >= MinGrams and <= MaxGrams ? (int)grams : null;
    }

    /// <summary>2900 → "2.9", 2650 → "2.65": as the start sheet's box takes it.</summary>
    public static string KgText(int grams) => (grams / 1000m).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// The weight and doneness a stored roast is cooked with, or null when it can't be: none kept, or out of range. The doneness
    /// is the stored one when the guide (if any) still has it, else the one <paramref name="liked"/>, else the guide's default; unspecified without a guide.
    /// </summary>
    public static (int Grams, Doneness Doneness)? Stored(int? grams, short? doneness, RoastProfile? profile, Doneness liked = Doneness.Unspecified)
    {
        if (grams is not { } g || !IsWeight(g)) return null;
        return (g, profile is null ? Doneness.Unspecified : RoastCalculator.DonenessOr(profile, (Doneness)(doneness ?? 0), liked));
    }
}
