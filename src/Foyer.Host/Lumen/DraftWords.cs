using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Foyer.Host.Lumen;

/// <summary>
/// What a change would do, for the person who presses it, when its part has no words of its own: each thing it's given, in full, by name. An id says nothing to
/// anyone, so it's shown as what the parts' own answers called it, and a change to something they haven't named isn't offered at all. The model has no say in it.
/// </summary>
internal sealed partial class DraftWords
{
    private const int Longest = 6000;
    private readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Takes in the names of what a tool found.</summary>
    public void Learn(JsonNode? found)
    {
        if (found is JsonArray many) foreach (var one in many) Learn(one);
        if (found is not JsonObject thing) return;
        if (Word(thing, "id") is { Length: > 0 } id && NameOf(thing) is { } name) names[id] = name;
        foreach (var (_, inner) in thing) Learn(inner);
    }

    private static string? NameOf(JsonObject thing)
    {
        var called = ((string[])["name", "title", "label"]).Select(k => Word(thing, k)).FirstOrDefault(n => n.Length > 0)
            ?? thing.Where(p => p.Key.EndsWith("Title", StringComparison.Ordinal) || (p.Key.EndsWith("Name", StringComparison.Ordinal))).Select(p => Word(thing, p.Key)).FirstOrDefault(n => n.Length > 0);
        // Two meals of one dish are told apart by their days.
        return called is null ? null : string.Join(", ", ((string[])[called, Word(thing, "date"), Word(thing, "slot").ToLowerInvariant()]).Where(w => w.Length > 0));
    }

    private static string Word(JsonObject of, string name) => of.TryGetPropertyValue(name, out var value) && value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : "";

    /// <summary>The words, or null with what to tell the model.</summary>
    public string? For(JsonObject arguments, out string wrong)
    {
        var lines = new List<string>();
        wrong = "";
        foreach (var (key, value) in arguments)
        {
            if (value is null) continue;
            if (Say(key, value) is not { } said)
            {
                wrong = $"Not suggested: {key} has an id that nothing you've looked up in this answer has with a name. Look it up first.";
                return null;
            }

            lines.Add($"{Spaced(key)}: {said}");
        }

        var all = string.Join('\n', lines);
        if (all.Length <= Longest) return all;
        wrong = "Not suggested: it's too much to check at a glance. Suggest less at once, or say how to do it in Foyer.";
        return null;
    }

    private string? Say(string key, JsonNode value)
    {
        switch (value)
        {
            case JsonArray many:
                var each = many.Where(m => m is not null).Select(m => Say(key, m!)).ToList();
                return each.Contains(null) ? null : each.Count == 0 ? "none" : string.Join(", ", each);
            case JsonObject inner:
                var parts = inner.Where(p => p.Value is not null).Select(p => (p.Key, Said: Say(p.Key, p.Value!))).ToList();
                return parts.Any(p => p.Said is null) ? null : $"({string.Join("; ", parts.Select(p => $"{Spaced(p.Key)}: {p.Said}"))})";
        }

        if (value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return value.GetValue<bool>() ? "yes" : "no";
        if (value.GetValueKind() != JsonValueKind.String) return value.ToJsonString();
        var text = value.GetValue<string>();
        if (names.TryGetValue(text, out var name)) return Quoted(name);
        return text.Length > 0 && (AnId().IsMatch(key) || Guid.TryParse(text, out _)) ? null : text.Length == 0 ? "nothing" : Quoted(text);
    }

    /// <summary>As written, on one line and with nothing unseen in it, so it can't pass for Foyer's own words. Not cut: what isn't shown can't be agreed to.</summary>
    private static string Quoted(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Replace('“', '\'').Replace('”', '\'').Replace('"', '\''))
        {
            if (char.IsWhiteSpace(c)) plain.Append(' ');
            else if (char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.Control)) plain.Append(c);
        }

        return $"“{Spaces().Replace(plain.ToString(), " ").Trim()}”";
    }

    /// <summary>"recipeId" is "Recipe".</summary>
    private static string Spaced(string key)
    {
        var words = Capitals().Replace(AnId().Replace(key, ""), " $1").Replace('_', ' ').Trim().ToLowerInvariant();
        return words.Length == 0 ? "It" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    [GeneratedRegex("(?:(?<=[a-z])Ids?|_ids?|^ids?)$")]
    private static partial Regex AnId();
    [GeneratedRegex("([A-Z])")]
    private static partial Regex Capitals();
    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}
