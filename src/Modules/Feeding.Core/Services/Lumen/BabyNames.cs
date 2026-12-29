using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Feeding.Services.Lumen;

/// <summary>
/// Takes the baby's name out of what's sent to a model: any part of it, wherever it's written. A tool's answer is JSON, so there it's done to
/// the values and not to their escapes. A food called after the baby loses the name too, and gets it back in what the model asks for, or
/// it wouldn't be known as the one that was reacted to. "Olive oil" stays that, though the baby is Olive. The other children's names go too, and
/// are told apart from the baby's, or what a note says of a brother would be read as the baby's.
/// </summary>
public sealed partial class BabyNames
{
    private const string Instead = "the baby", Another = "another child", Either = "one of the children", Before = @"(?<![\p{L}\p{N}\p{M}])", After = @"(?![\p{L}\p{N}\p{M}])";

    /// <summary>Also words, or foods: these go only where they have a capital, or "may" would be taken out of every rule.</summary>
    private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        "May", "Will", "Grace", "Mark", "Rose", "Hope", "Faith", "Joy", "Art", "Bill", "Grant", "Pat", "Sunny", "Summer", "Sky", "Drew", "Rich", "Baby",
        "An", "My", "So", "Eve", "Dawn", "Autumn", "April", "June", "August", "Ivy", "Lily", "Daisy", "Iris", "Violet", "Robin", "Jay", "Angel", "Star", "River", "Sandy",
        "Frank", "Miles", "Chase", "Hunter", "Young", "Long", "Little", "Small", "Brown", "Green", "White", "Black", "Day", "Day's", "Rice", "Bean", "Berry", "Cook", "Baker",
    };

    private static readonly HashSet<string> Foods = new(StringComparer.OrdinalIgnoreCase)
    {
        "Olive", "Clementine", "Ginger", "Basil", "Rosemary", "Sage", "Honey", "Plum", "Peach", "Cherry", "Apple", "Saffron", "Juniper", "Pepper", "Kale", "Coco", "Cocoa",
        "Fig", "Bean", "Berry", "Poppy", "Maple", "Brie", "Colby", "Graham", "Caesar", "Dill", "Candy", "Hazel", "Almond", "Rice", "Rose", "Violet", "Pearl", "Anise", "Fennel", "Romaine", "Jack",
    };

    // Between names, and on their own in other languages' text.
    private static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase) { "de", "da", "di", "du", "del", "der", "den", "la", "le", "van", "von", "bin", "al", "el", "and", "of", "the" };

    private readonly Regex name;
    private readonly HashSet<string> kept = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> back = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> mine, others;

    private BabyNames(List<string> own, List<string> theirs, IEnumerable<string> known)
    {
        (mine, others) = (own.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase), theirs.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var parts = own.Concat(theirs).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var one = "(?:" + string.Join('|', parts.SelectMany(p => new[] { p, Plain(p) }.Distinct()).Select(p => Words.Contains(p) || Foods.Contains(p) || Small.Contains(p)
            ? $"{Written(Capital(p))}|{Written(p.ToUpperInvariant())}" : $"(?i:{Written(p)})")) + ")";
        var names = $@"{Before}{one}(?:[\s\-]+{one})*{After}";
        // Written without spaces, the next word follows straight on.
        if (parts.Where(p => Unspaced().IsMatch(p)).Select(Regex.Escape).ToList() is { Count: > 0 } unspaced) names = $"(?:{string.Join('|', unspaced)})|{names}";
        var all = known.Select(k => Whole(k.Trim())).Where(k => k.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var only = new Regex(names, RegexOptions.CultureInvariant);
        foreach (var k in all.Where(k => only.IsMatch(k)))
        {
            // A food's own name, and not a "Clementine's mash".
            if (only.Matches(k).All(m => Foods.Contains(m.Value) && !Regex.IsMatch(k[(m.Index + m.Length)..], "^['’]s"))) kept.Add(k);
            else if (only.Replace(k, m => Called(m.Value)) is var called && !all.Contains(called)) back.TryAdd(called.Replace('’', '\''), k);
        }

        // One that is the name and nothing more can't be told from it in a sentence: only where it's a value by itself.
        var whole = kept.Where(k => only.Match(k).Length < k.Length).OrderByDescending(k => k.Length).Select(Regex.Escape).ToList();
        name = new(whole.Count == 0 ? names : $"(?<kept>{Before}(?i:{string.Join('|', whole)}){After})|{names}", RegexOptions.CultureInvariant);
    }

    /// <summary>Null when there's no name to take out. <paramref name="known"/> is what the family's foods, meals and medicines are called, <paramref name="others"/> the other children.</summary>
    public static BabyNames? Of(string? name, IEnumerable<string> known, IEnumerable<string>? others = null)
    {
        var (own, theirs) = (Parts(name), (others ?? []).SelectMany(Parts).ToList());
        return own.Count + theirs.Count == 0 ? null : new(own, theirs, known);
    }

    private static List<string> Parts(string? name)
    {
        var all = Whole(name ?? "").Split([' ', '\t', '-', ',', '.', '"', '(', ')'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.Length > 1 || Unspaced().IsMatch(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // "Al" is somebody's whole name.
        return all.Where(p => !Small.Contains(p)).ToList() is { Count: > 0 } some ? some : all;
    }

    /// <summary>Words, or JSON, without it.</summary>
    public string? Without(string? text) => text is null ? null : Json(text, value => kept.Contains(Whole(value.Trim())) ? value : Take(value)) ?? Take(text);

    /// <summary>What a model asks a tool for, with the foods called what they are here.</summary>
    public string Back(string arguments) => Json(arguments, value => back.GetValueOrDefault(Whole(value.Trim()).Replace('’', '\''), value)) ?? arguments;

    private string Take(string text) => name.Replace(Whole(text), m => m.Groups["kept"].Success ? m.Value : Called(m.Value));

    /// <summary>Whose the names written together are. A surname they share goes with the name beside it; by itself it's any of theirs.</summary>
    private string Called(string names)
    {
        if (others.Count == 0) return Instead;
        var (said, run, gap, whose) = (new StringBuilder(), new HashSet<string>(StringComparer.OrdinalIgnoreCase), "", (bool?)null);
        foreach (var word in Between().Split(names))
        {
            if (Between().IsMatch(word))
            {
                gap = word;
                continue;
            }

            var key = Key(word);
            bool? one = mine.Contains(key) == others.Contains(key) ? null : mine.Contains(key);
            if (one is not null && whose is not null && one != whose)
            {
                End();
                said.Append(gap);
            }

            whose = one ?? whose;
            run.Add(key);
        }

        End();
        return said.ToString();

        void End()
        {
            // All there is of the baby's own name is the baby, though another was once called that too.
            said.Append(whose is { } its ? its ? Instead : Another : mine.Count > 0 && mine.IsSubsetOf(run) ? Instead : Either);
            run.Clear();
            whose = null;
        }
    }

    private static string Key(string word) => Regex.Replace(Plain(Whole(word)), "[’‘ʼ]", "'");

    [GeneratedRegex(@"([\s\-]+)")]
    private static partial Regex Between();

    private static string? Json(string text, Func<string, string> change)
    {
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..]) return null;
        try
        {
            return Each(JsonNode.Parse(text), change)?.ToJsonString();
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonNode? Each(JsonNode? node, Func<string, string> change)
    {
        switch (node)
        {
            case JsonObject o:
                var made = new JsonObject();
                foreach (var (key, value) in o) made[change(key)] = Each(value, change);
                return made;
            case JsonArray a:
                return new JsonArray([.. a.Select(one => Each(one, change))]);
            default:
                return node?.GetValueKind() == JsonValueKind.String ? JsonValue.Create(change(node.GetValue<string>())) : node?.DeepClone();
        }
    }

    /// <summary>One way of writing each letter. Half an emoji, from words cut short, can't be: it's dropped for a mark.</summary>
    private static string Whole(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)).Normalize();

    /// <summary>With any apostrophe: phones type a curly one.</summary>
    private static string Written(string word) => Regex.Replace(Regex.Escape(word), "['’‘ʼ]", "['’‘ʼ]");

    /// <summary>Thai, Lao, Burmese, Khmer, Japanese and Chinese; and Korean, where endings join on.</summary>
    [GeneratedRegex(@"[\u0E00-\u0EFF\u1000-\u109F\u1780-\u17FF\u3040-\u30FF\u3400-\u9FFF\uAC00-\uD7AF]")]
    private static partial Regex Unspaced();

    private static string Capital(string word) => word[..1].ToUpperInvariant() + word[1..].ToLowerInvariant();

    /// <summary>Zoe, for Zoë.</summary>
    private static string Plain(string word) => string.Concat(word.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Normalize();
}
