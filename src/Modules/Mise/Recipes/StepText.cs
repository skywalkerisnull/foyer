using System.Globalization;
using System.Text.RegularExpressions;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Pantry;

namespace Mise.Server.Recipes;

/// <summary>
/// Amounts inside a step's words (ADR-0010): "Dissolve the {yeast}." names an ingredient in curly brackets, and is read as "Dissolve the
/// 3 g (1 tsp) yeast." at the servings being cooked. A name that's no ingredient (any more) is just its words, so the brackets are only
/// ever seen in the editor. Pure; <see cref="Show"/>, <see cref="Plain"/> and <c>Find</c> have a copy in <c>js/cook-calc.js</c>.
/// </summary>
public static partial class StepText
{
    /// <summary>The step as it's read.</summary>
    /// <param name="text">As written.</param>
    /// <param name="lines">All the recipe's lines, at its own servings.</param>
    /// <param name="scale">What the amounts are multiplied by.</param>
    /// <param name="picks">What's picked from its pick groups (null: the defaults). A line that isn't used has no amount to give.</param>
    /// <param name="size">For a pizza dough, how big each pizza is: what <c>{size}</c> is read as.</param>
    /// <param name="count">For a pizza dough, how many bases are being made: what <c>{count}</c> is read as; 0 for any other recipe.</param>
    public static string Show(string text, IReadOnlyList<Ingredient> lines, double scale = 1, IngredientPicks? picks = null, string? size = null, int count = 0) => Replace(text, name =>
    {
        var said = Said(name);
        if (size is not null && IsSize(said) && !Called(said, lines)) return size;
        if (count > 0 && IsCount(said) && !Called(said, lines)) return count.ToString(CultureInfo.InvariantCulture);
        if (Find(name, lines, picks).Line is not { HasQuantity: true } line || !IngredientPicking.Uses(line, lines, picks)) return said;
        return $"{AmountText.InWords(AmountText.Scaled(line, scale))} {said}";
    });

    /// <summary>The step's words without any amounts: which ingredients it names is told from these.</summary>
    public static string Plain(string text) => Replace(text, Said);

    /// <summary>What to tell someone saving it, or null when every name is one of the recipe's ingredients.</summary>
    /// <param name="sized">Whether the recipe says what bases it makes, so <c>{size}</c> and <c>{count}</c> may be written.</param>
    public static string? Problem(string text, IReadOnlyList<Ingredient> lines, bool sized = false)
    {
        if (!Bracketed(text)) return null;
        foreach (Match m in Named().Matches(text))
        {
            var name = m.Groups["name"].Value.Trim();
            if (IngredientMatch.Words(name).Length == 0) return "write an ingredient's name between the { and }, like {flour}.";
            var (line, could) = Find(name, lines, null);
            if (line is not null || (sized && (IsSize(name) || IsCount(name)))) continue;
            if (IsSize(name) && could.Count == 0) return "“{size}” is how big a pizza is: say what bases the recipe makes, under Advanced, to write it.";
            if (IsCount(name) && could.Count == 0) return "“{count}” is how many pizzas are made: say what bases the recipe makes, under Advanced, to write it.";
            if (could.Count == 0) return $"“{{{name}}}” isn't one of the ingredients. Write it as the ingredients do, or take off the {{ and }}.";
            var names = could.Select(l => NameOf(l, lines)).OfType<string>().Distinct().Take(3).ToList();
            return names.Count < 2
                ? $"“{{{name}}}” is in the ingredients more than once. Add a note to tell them apart, like “butter, melted”, and write {{butter, melted}}."
                : $"“{{{name}}}” could be {string.Join(" or ", names.Select(n => $"{{{n}}}"))}. Write the one you mean.";
        }

        return Bracketed(Named().Replace(text, "")) ? "there's a { or } on its own. Write an ingredient as {flour}, or take it out." : null;
    }

    /// <summary>What to write between the brackets for this line and no other: its name, or its name and note. Null when nothing tells it apart.</summary>
    public static string? NameOf(Ingredient line, IReadOnlyList<Ingredient> lines) =>
        new[] { line.Name, line.Note.Length > 0 ? $"{line.Name}, {line.Note}" : "" }
            .Select(n => n.Trim())
            .FirstOrDefault(n => n.Length > 0 && !Bracketed(n) && Said(n).Length > 0 && ReferenceEquals(Find(n, lines, null).Line, line));

    /// <summary>
    /// The step with <paramref name="name"/>'s amount put in: around the first words that already say it ("Stir in the yeast" for "dry yeast"),
    /// taking the place of the same amount typed before them, else at the end.
    /// </summary>
    public static string Insert(string text, string name, IReadOnlyList<Ingredient> lines)
    {
        text = text.Trim();
        if (Find(name, lines, null).Line is not { } line) return text;
        var full = NameOf(line, lines) ?? name.Trim();
        var words = Words(Named().Replace(text, m => new string('\0', m.Length))); // one that's in brackets already isn't said again
        var wanted = IngredientMatch.Words(line.Name);
        for (var from = 0; from < wanted.Length; from++)
        {
            var part = wanted[from..];
            if (part[^1].Length < 3) break;
            for (var at = 0; at + part.Length <= words.Count; at++)
            {
                if (!part.SequenceEqual(words.Skip(at).Take(part.Length).Select(w => w.Folded))) continue;
                var (start, end) = (words[at].Start, words[at + part.Length - 1].End);
                var said = text[start..end];
                // The words themselves when they're enough, else the name that is.
                var token = ReferenceEquals(Find(said, lines, null).Line, line) ? said : full;
                var before = text[..start];
                if (Aside().Replace(before, " ") is var plain && plain != before && Typed().IsMatch(plain)) before = plain; // "500 g (4 cups) flour"
                if (Typed().Match(before) is { Success: true } typed)
                {
                    if (!SameAmount(typed, line)) continue; // "100 g of the butter" is only some of it
                    start = typed.Index;
                }

                return $"{text[..start]}{{{token}}}{text[end..]}";
            }
        }

        return $"{text} {{{full}}}".TrimStart();
    }

    /// <summary>The line a name means. The first of these that any fit: name and note as written, the name, part of the name, part of name and note.</summary>
    private static (Ingredient? Line, IReadOnlyList<Ingredient> Could) Find(string name, IReadOnlyList<Ingredient> lines, IngredientPicks? picks)
    {
        var words = IngredientMatch.Words(name);
        if (words.Length == 0) return (null, []);
        static string[] Whole(Ingredient l) => IngredientMatch.Words($"{l.Name} {l.Note}");
        foreach (var fits in new Func<Ingredient, bool>[]
        {
            l => Whole(l).SequenceEqual(words), l => IngredientMatch.Words(l.Name).SequenceEqual(words),
            l => Within(words, IngredientMatch.Words(l.Name)), l => Within(words, Whole(l)),
        })
        {
            var could = lines.Where(fits).ToList();
            if (could.Count == 0) continue;
            if (could.Count == 1) return (could[0], could);
            // "{chicken}" of thighs or breast: whichever is used, as only one ever is.
            var group = could[0].PickGroup;
            return group.Length > 0 && could.TrueForAll(l => l.PickOne && string.Equals(l.PickGroup, group, StringComparison.OrdinalIgnoreCase))
                ? (could.Find(l => IngredientPicking.Uses(l, lines, picks)) ?? could[0], could) : (null, could);
        }

        return (null, []);
    }

    /// <summary>What a dough's step writes for how big the pizza is that night: "Stretch each ball to {size}."</summary>
    private static bool IsSize(string name) => name.Trim().Equals("size", StringComparison.OrdinalIgnoreCase);

    /// <summary>And for how many are made: "Divide into {count} equal pieces."</summary>
    private static bool IsCount(string name) => name.Trim().Equals("count", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether an ingredient has just this name, and so keeps it.</summary>
    private static bool Called(string name, IReadOnlyList<Ingredient> lines) => IngredientMatch.Words(name) is var words && lines.Any(l => IngredientMatch.Words(l.Name).SequenceEqual(words));

    private static bool Within(string[] words, string[] all) =>
        Enumerable.Range(0, Math.Max(0, all.Length - words.Length + 1)).Any(at => all.AsSpan(at, words.Length).SequenceEqual(words));

    /// <summary>"butter" of "butter, melted": the note only says which.</summary>
    private static string Said(string name) => name.Split(',')[0].Trim();

    private static bool Bracketed(string text) => text.Contains('{') || text.Contains('}');

    private static string Replace(string text, Func<string, string> with) =>
        Bracketed(text) ? Named().Replace(text, m => with(m.Groups["name"].Value)).Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal) : text;

    private static bool SameAmount(Match typed, Ingredient line)
    {
        if (!IngredientParser.TryParseQuantity(typed.Groups["qty"].Value.Trim(), out var quantity)) return false;
        var unit = typed.Groups["unit"].Value;
        return Same(line.HasQuantity, line.Quantity, line.Unit) || Same(line.HasSecondQuantity, line.SecondQuantity, line.SecondUnit);
        bool Same(bool has, double its, string itsUnit) =>
            has && Math.Abs(its - (double)quantity) < 0.001 && (unit.Length == 0 ? itsUnit.Length == 0 : IngredientParser.UnitOf(unit) == itsUnit);
    }

    private static List<(string Folded, int Start, int End)> Words(string text)
    {
        var words = new List<(string, int, int)>();
        foreach (Match m in Word().Matches(text)) words.Add((IngredientMatch.Words(m.Value)[0], m.Index, m.Index + m.Length));
        return words;
    }

    [GeneratedRegex(@"\{(?<name>[^{}]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    // What IngredientMatch.Words splits at, and the brackets already there.
    [GeneratedRegex(@"[^ \t,()/\-.;:\0]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"\s*\([^()]*\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Aside();

    // "500 g ", "4 cups of the ", "3 " right before a word.
    [GeneratedRegex(@"(?<![\d/.½⅓⅔¼¾⅛⅜⅝⅞])(?<qty>\d+\s+\d+/\d+|\d+/\d+|\d+(?:\.\d+)?\s*[½⅓⅔¼¾⅛⅜⅝⅞]?|[½⅓⅔¼¾⅛⅜⅝⅞])\s*(?:(?<unit>[a-zA-Z]+)\s+)??(?:of\s+)?(?:the\s+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Typed();
}
