using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace Foyer.Host.Assistants;

/// <summary>A tool that only looks, and what it was asked for.</summary>
internal sealed record Lookup(string Tool, JsonObject Arguments);

/// <summary>
/// All a call would be given, for the person who says yes to it: under its part's own words, which may be about one thing in it. Each has the name the tool gives it,
/// so there's nowhere for a model to put words of its own. An id says nothing to anyone, so it's shown as what the parts' answers called it. One that's a number may be the id of
/// several things, so it's known by its part and by what kind of thing it is too: medicine 3 is neither food 3 nor 3 mL.
/// </summary>
/// <param name="unnamed">Whether an id nobody has named is shown as it is. Otherwise the call isn't suggested at all.</param>
internal sealed partial class DraftWords(bool unnamed = false, int longest = 12_000)
{
    private readonly Dictionary<string, (string Name, int From)> names = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Those that are numbers. No name when there were two.</summary>
    private readonly Dictionary<(string Part, string Kind, long Id), (string? Called, string Name, int From)> numbered = [];
    private readonly List<Lookup> lookups = [];
    private readonly SortedSet<int> used = [];
    /// <summary>What's nought in a list's items without being said there, to be said once under it.</summary>
    private readonly List<string> unsaid = [];

    /// <summary>What was looked up to name the things in the last call asked about, to be looked up again before it's made.</summary>
    public IReadOnlyList<Lookup> Used => [.. used.Select(u => lookups[u])];

    /// <summary>The tool whose call is being put into words.</summary>
    private ToolFacts? asked;

    /// <summary>Takes in the names of what a tool found.</summary>
    public void Learn(Lookup from, JsonNode? found, ToolFacts? by = null)
    {
        lookups.Add(from);
        // One thing by its id is that kind of thing, though nothing in the answer says so.
        var kind = found is JsonObject one && one["id"] is { } its && by?.Ids.FirstOrDefault(i => from.Arguments[i.Key] is { } sent && Number(sent) is { } n && n == Number(its)).Value is { } said ? KindOf(said) : null;
        Learn(found, by?.Part ?? "", kind);
    }

    private void Learn(JsonNode? found, string part, string? kind)
    {
        if (found is JsonArray many) foreach (var one in many) Learn(one, part, kind);
        if (found is not JsonObject thing) return;
        if (thing["id"] is { } its && Called(thing) is { } called)
        {
            if (Number(its) is not { } number)
            {
                if (Word(thing, "id") is { Length: > 0 } id) names[id] = (NameOf(thing)!, lookups.Count - 1);
            }
            else if (kind is not null) Number(part, kind, number, called, NameOf(thing)!);
        }

        foreach (var (key, inner) in thing)
        {
            Learn(inner, part, KindOf(key));
            // "medicineId" with "medicineName" beside it.
            if (inner is not null && key.EndsWith("Id", StringComparison.Ordinal) && Number(inner) is { } other && ((string[])["Name", "Title"]).Select(n => Word(thing, key[..^2] + n)).FirstOrDefault(n => n.Length > 0) is { } theirs) Number(part, KindOf(key[..^2]), other, theirs, theirs);
        }
    }

    private void Number(string part, string kind, long id, string called, string name)
    {
        var key = (part, kind, id);
        // Two things under one name for their kind: nobody can tell which is meant.
        numbered[key] = numbered.TryGetValue(key, out var known) && known.Called != called ? (null, "", 0) : (called, name, lookups.Count - 1);
    }

    /// <summary>A whole number, written as one or as text, which is how the larger ones come.</summary>
    private static long? Number(JsonNode value) => long.TryParse(value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>"foods" and "Foods" are of the kind "food", "nappies" of "nappy".</summary>
    private static string KindOf(string name)
    {
        var one = name.ToLowerInvariant();
        return one.EndsWith("ies", StringComparison.Ordinal) ? one[..^3] + "y"
            : ((string[])["shes", "ches", "xes", "sses"]).Any(e => one.EndsWith(e, StringComparison.Ordinal)) ? one[..^2]
            : one.EndsWith('s') && !one.EndsWith("ss", StringComparison.Ordinal) ? one[..^1] : one;
    }

    private static string? Called(JsonObject thing) => ((string[])["name", "title", "label"]).Select(k => Word(thing, k)).FirstOrDefault(n => n.Length > 0)
        ?? thing.Where(p => p.Key.EndsWith("Title", StringComparison.Ordinal) || p.Key.EndsWith("Name", StringComparison.Ordinal)).Select(p => Word(thing, p.Key)).FirstOrDefault(n => n.Length > 0);

    private static string? NameOf(JsonObject thing)
    {
        var called = Called(thing);
        // Two meals of one dish are told apart by their days.
        return called is null ? null : string.Join(", ", ((string[])[called, Word(thing, "date"), AKind().Replace(Word(thing, "slot"), "").Replace('_', ' ').ToLowerInvariant()]).Where(w => w.Length > 0));
    }

    private static string Word(JsonObject of, string name) => of.TryGetPropertyValue(name, out var value) && value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : "";

    /// <summary>The words, or null with what to tell the model.</summary>
    /// <param name="theirs">The part's own, if it has some.</param>
    /// <param name="facts">What Foyer knows of the tool. Without it a number that's an id has no name.</param>
    public string? For(Tool tool, JsonObject arguments, string? theirs, out string wrong, ToolFacts? facts = null)
    {
        used.Clear();
        asked = facts;
        // One that sets something as a whole may clear what it isn't given. One that adds has nothing to clear.
        var sets = tool.Annotations is { DestructiveHint: true } or { IdempotentHint: true };
        try
        {
            var all = string.Join('\n', Lines(new(tool.InputSchema, tool.InputSchema), arguments, sets, null).Prepend(theirs).Where(l => !string.IsNullOrEmpty(l)));
            wrong = all.Length > longest ? "Not suggested: it's too much to check at a glance. Suggest less at once, or say how to do it in Foyer." : "";
            return all.Length > longest ? null : all;
        }
        catch (CantSayException e)
        {
            wrong = e.Message;
            return null;
        }
    }

    private sealed class CantSayException(string message) : Exception(message);

    /// <summary>What a tool says of a value it takes.</summary>
    private readonly record struct Shape(JsonElement Whole, JsonElement Here)
    {
        public Shape? At(string name)
        {
            if (Here.ValueKind != JsonValueKind.Object || !Here.TryGetProperty(name, out var there)) return null;
            for (var i = 0; i < 10 && there.ValueKind == JsonValueKind.Object && there.TryGetProperty("$ref", out var to) && to.GetString() is ['#', ..] path; i++)
            {
                there = Whole;
                foreach (var step in path.Split('/').Skip(1).Select(s => s.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)))
                {
                    if (there.ValueKind == JsonValueKind.Array && int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < there.GetArrayLength()) there = there[n];
                    else if (there.ValueKind != JsonValueKind.Object || !there.TryGetProperty(step, out there)) return null;
                }
            }

            return this with { Here = there };
        }

        public string About => At("description") is { Here.ValueKind: JsonValueKind.String } about ? about.Here.GetString()! : "";
        public bool Lists(string value) => At("enum") is { Here.ValueKind: JsonValueKind.Array } all && all.Here.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == value);
    }

    private IEnumerable<string> Lines(Shape shape, JsonObject given, bool sets, string? within)
    {
        var known = shape.At("properties");
        foreach (var (key, value) in given)
        {
            if (known?.At(key) is not { } its) throw new CantSayException(within is null ? $"It doesn't take {key}." : $"It doesn't take something in {within}.");
            if (within is null && key == ToolFacts.OnceId && value is JsonValue once && once.TryGetValue<string>(out var uuid) && Guid.TryParse(uuid, out _)) continue;
            if (value is null || (within is not null && IsUsual(key, value, its))) continue;
            if (within is null) unsaid.Clear();
            var said = Say(key, value, its, sets);
            yield return $"{Spaced(key)}: {said}{(sets && within is null && IsNothing(value) ? Clue(its, Clears()) : "")}";
            if (within is null && unsaid.Count > 0) yield return $"{Spaced(key)}, where it isn't said: {string.Join(", ", unsaid)}";
        }

        if (known is not { } all) yield break;
        foreach (var left in all.Here.EnumerateObject().Where(p => !given.TryGetPropertyValue(p.Name, out var value) || value is null))
        {
            if (within is null && left.Name == ToolFacts.OnceId) continue;
            var its = all.At(left.Name)!.Value;
            var usual = its.At("default") is { Here.ValueKind: not JsonValueKind.Null } d ? JsonNode.Parse(d.Here.GetRawText()) : null;
            if (within is not null && usual is not null && IsUsual(left.Name, usual, its)) continue;
            if (usual is not null && (sets || !IsNothing(usual))) yield return $"{Spaced(left.Name)}: {Say(left.Name, usual, its, sets)}{(within is null && IsNothing(usual) ? Clue(its, LeftOut()) : "")}";
            else if (usual is null && sets && within is null && Clue(its, LeftOut()) is { Length: > 0 } clue) yield return $"{Spaced(left.Name)}: left out{clue}";
        }

        // Nought is mostly nothing said, forty times over in a long recipe. In a tool that sets things it may take something away.
        bool IsUsual(string key, JsonNode value, Shape its)
        {
            if (!IsNothing(value) || its.At("default") is not { } usual || usual.Here.GetRawText() != value.ToJsonString()) return false;
            var says = $"{Spaced(key).ToLowerInvariant()} {Say(key, value, its, sets)}";
            if (sets && !unsaid.Contains(says)) unsaid.Add(says);
            return true;
        }
    }

    private static bool IsNothing(JsonNode value) => value is JsonArray { Count: 0 } || (value is JsonValue v && v.ToJsonString() is "\"\"" or "0" or "false");

    /// <summary>What the tool itself says of leaving it out, or of nothing.</summary>
    private static string Clue(Shape its, Regex about) => Sentences().Split(its.About).FirstOrDefault(s => about.IsMatch(s)) is { } clue ? $" ({Quoted(clue)})" : "";

    private string Say(string key, JsonNode value, Shape its, bool sets)
    {
        switch (value)
        {
            case JsonArray many:
                var each = its.At("items") ?? new Shape(its.Whole, default);
                return many.Count == 0 ? "none" : string.Join(", ", many.Select(m => m is null ? "nothing" : Say(key, m, each, sets)));
            case JsonObject inner: return string.Join("; ", Lines(its, inner, sets, key)) is { Length: > 0 } lines ? $"({lines})" : "(nothing set)";
        }

        if (value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return value.GetValue<bool>() ? "yes" : "no";
        // Only the tool's own arguments can say what they are; what's inside one goes by its name.
        var kind = asked?.Ids.GetValueOrDefault(key) is { } said ? KindOf(said) : AnId().IsMatch(key) && AnId().Replace(key, "") is { Length: > 0 } of ? KindOf(of) : null;
        var isId = kind is not null || AnId().IsMatch(key);
        if (value.GetValueKind() != JsonValueKind.String && !isId) return value.ToJsonString();
        if (isId && value.GetValueKind() != JsonValueKind.String && IsNothing(value) && its.At("default") is { } none && none.Here.GetRawText() == value.ToJsonString()) return "none";
        if (isId && Number(value) is { } number)
        {
            if (kind is not null && numbered.TryGetValue((asked?.Part ?? "", kind, number), out var thing) && thing.Called is not null)
            {
                used.Add(thing.From);
                return Quoted(thing.Name);
            }

            if (unnamed) return $"{number.ToString(CultureInfo.InvariantCulture)} (an id)";
            throw new CantSayException(kind is null
                ? $"Not suggested: nothing says what {key} is the id of, so its name can't be shown. Look it up, and tell them how to do this in Foyer themselves."
                : $"Not suggested: {key} has an id that nothing you've looked up in this answer has with a name. Look it up first, in a list.");
        }

        if (value.GetValueKind() != JsonValueKind.String) return unnamed ? value.ToJsonString() + " (an id)" : throw new CantSayException($"Not suggested: {key} isn't an id. Look it up first.");
        var text = value.GetValue<string>();
        if (text.Length == 0) return "nothing";
        // As Foyer writes one in. Said by its own offset, so it's the same whoever looks and whenever.
        if (asked?.Times.Contains(key) == true && DateTimeOffset.TryParseExact(text, ToolFacts.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) return at.ToString("d MMMM yyyy, h:mm tt '(UTC'zzz')'", CultureInfo.InvariantCulture).Replace("AM", "am", StringComparison.Ordinal).Replace("PM", "pm", StringComparison.Ordinal);
        if (its.Lists(text)) return Spaced(text);
        if (names.TryGetValue(text, out var name))
        {
            used.Add(name.From);
            // Where a tool takes words, the id itself is what it would write.
            return isId ? Quoted(name.Name) : $"{Quoted(text)} ({Quoted(name.Name)})";
        }

        if (!isId && !Guid.TryParse(text, out _)) return Quoted(text);
        return unnamed ? Quoted(text) + " (an id)" : throw new CantSayException($"Not suggested: {key} has an id that nothing you've looked up in this answer has with a name. Look it up first.");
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

    /// <summary>"recipeId" is "Recipe", "AirFryer" is "Air fryer".</summary>
    private static string Spaced(string key)
    {
        var words = Capitals().Replace(AnId().Replace(key, ""), " $1").Replace('_', ' ').Trim().ToLowerInvariant();
        return words.Length == 0 ? "It" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    [GeneratedRegex("(?:(?<=[a-z])Ids?|_ids?|^ids?)$")]
    private static partial Regex AnId();
    /// <summary>What an enum's values start with in a part's answers: "MEAL_SLOT_DINNER".</summary>
    [GeneratedRegex("^[A-Z_]*SLOT_")]
    private static partial Regex AKind();
    [GeneratedRegex("(?<![A-Z_]|^)([A-Z])")]
    private static partial Regex Capitals();
    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=[.!?;])\s+")]
    private static partial Regex Sentences();
    [GeneratedRegex(@"\b(?:leave|left) out\b", RegexOptions.IgnoreCase)]
    private static partial Regex LeftOut();
    [GeneratedRegex(@"\b(?:empty|clears?|0 for|0 means|none)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Clears();
}
