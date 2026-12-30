using System.Text.RegularExpressions;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Recipes;

/// <summary>
/// Tells whether what a line says in brackets is its amount measured another way: "500 g flour (4 cups)", "1.5 g dry yeast (about ½ tsp)".
/// It then grows with the servings as the first does, so it must be all of the line's amount and nothing else: not each one's size
/// ("2 eggplants (300 g each)"), a pack's ("1 can (400 g)"), a rate, a range or how something is made. Unsure, it stays in the note. Pure.
/// </summary>
internal static partial class SecondMeasure
{
    // How much of one another two measures are, near enough to tell the same amount from another one.
    private static readonly Dictionary<string, (char Kind, double Size)> Measures = new(StringComparer.Ordinal)
    {
        ["mg"] = ('g', 0.001), ["g"] = ('g', 1), ["kg"] = ('g', 1000), ["oz"] = ('g', 28.35), ["lb"] = ('g', 453.6),
        ["ml"] = ('l', 1), ["l"] = ('l', 1000), ["tsp"] = ('l', 5), ["tbsp"] = ('l', 17.5), ["cup"] = ('l', 250),
    };

    // How it's measured or cut: these may follow the amount and stay in the note. "Drained" or "cooked" would be of something else.
    private static readonly HashSet<string> How = new(StringComparer.OrdinalIgnoreCase)
    {
        "packed", "firmly", "loosely", "lightly", "tightly", "heaped", "heaping", "level", "scant", "generous", "sifted", "unsifted",
        "finely", "roughly", "coarsely", "thinly", "thickly", "chopped", "diced", "grated", "sliced", "crushed", "mashed", "melted", "softened",
    };

    /// <summary>The second amount and what's left of the brackets for the note, or null when it isn't one.</summary>
    /// <param name="aside">What's in the brackets.</param>
    /// <param name="line">The line so far: its first amount.</param>
    /// <param name="outside">The rest of the line, without its amount and brackets.</param>
    public static (double Quantity, string Unit, string Left)? Read(string aside, Ingredient line, string outside)
    {
        // "1 cup plus 2 tbsp flour (160 g)": of which?
        if (AnotherAmount().IsMatch(outside)) return null;
        var text = About().Replace(aside, "");
        if (IngredientParser.AmountAt(text) is not { Range: false } amount || UnitWord().Match(amount.After) is not { Success: true } word) return null;
        var said = word.Groups["unit"].Value;
        if (said is "c" or "C" or "t" or "T" || IngredientParser.UnitOf(said) is not { } unit || unit == line.Unit) return null;

        var rest = word.Groups["rest"].Value;
        var cut = rest.IndexOfAny([',', ';']);
        var (beside, after) = cut < 0 ? (rest, "") : (rest[..cut], rest[(cut + 1)..].Trim());
        var total = Total().IsMatch(beside);
        beside = Total().Replace(beside, " ").Trim().TrimEnd('.');
        if (beside.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => !How.Contains(w)) || SomethingElse().IsMatch(after)) return null;

        // Of several, or a pack, it could be the size of each. Of one thing it's all there is.
        var measured = Measures.TryGetValue(line.Unit, out var first);
        if (!measured && !total && (line.Quantity != 1 || Pack().IsMatch(line.Unit) || Pack().IsMatch(outside))) return null;
        var quantity = (double)Math.Round(amount.Quantity, 4);
        if (quantity <= 0) return null;
        if (measured && Measures.TryGetValue(unit, out var second) && first.Kind == second.Kind
            && quantity * second.Size / (line.Quantity * first.Size) is < 0.7 or > 1.4) return null;

        return (quantity, unit, string.Join(", ", new[] { beside, after }.Where(s => s.Length > 0)));
    }

    [GeneratedRegex(@"^(?:(?:about|around|approx\.?|approximately|roughly)\s+|[~≈=]\s*)+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex About();

    [GeneratedRegex(@"^(?<unit>[a-zA-Z]+)\.?(?=$|[\s,;])\s*(?<rest>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnitWord();

    [GeneratedRegex(@"\b(?:in\s+total|total|altogether|all\s+up)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Total();

    [GeneratedRegex(@"(?:[+&,/]|\b(?:plus|and|or)\b)\s*(?:(?:about|another|extra)\s+)*[\d½⅓⅔¼¾⅕⅖⅗⅘⅙⅚⅛⅜⅝⅞]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AnotherAmount();

    [GeneratedRegex(@"[\d½⅓⅔¼¾⅕⅖⅗⅘⅙⅚⅛⅜⅝⅞]|\b(?:each|per|every|drained|undrained|cooked|uncooked|raw|dry|dried|weight|or|if|when|before|after|without|with)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SomethingElse();

    [GeneratedRegex(@"\b(?:cans?|tins?|packets?|packs?|packages?|pkts?|sachets?|jars?|bottles?|box(?:es)?|bags?|cartons?|tubs?|tubes?|punnets?|blocks?)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Pack();
}
