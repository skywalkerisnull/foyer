namespace Foyer;

/// <summary>
/// The API methods an assistant's tool calls: every one, since a part takes an assistant's call only for the methods its tool names. A test
/// fails when a method has no tool, so an assistant can always do what the app can.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RpcAttribute(params string[] names) : Attribute
{
    public IReadOnlyList<string> Names { get; } = names;
}

/// <summary>A tool that changes something and is called for what it answers: a link to open, who someone is. Lumen isn't given it, as a draft has nowhere to show the answer.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ForItsAnswerAttribute : Attribute;

/// <summary>A tool that waits for the person's yes each time, in Foyer: what can't be undone, or leaves the house.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AsksFirstAttribute : Attribute
{
    /// <summary>
    /// A method of the same class that says what it would do to what, so the person isn't shown an id: it takes the call's arguments
    /// (<c>IReadOnlyDictionary&lt;string, JsonElement&gt;</c>) and a token, and answers with a few words, or null when this one
    /// needn't ask. Its own <see cref="RpcAttribute"/> says what it reads. When what it's about isn't there it throws, and nothing is asked. It's asked
    /// again as the call runs, and a different answer needs a new yes. Names in it go through <see cref="Named"/>.
    /// </summary>
    public string? Says { get; init; }

    /// <summary>A name somebody or some assistant may have written, so it can't pass for Foyer's own words: quoted, on one line, and cut short.</summary>
    public static string Named(string name)
    {
        var plain = new string([.. name.Where(c => char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator) || c is '\n' or '\t')])
            .Replace('“', '\'').Replace('”', '\'').Replace('"', '\'');
        var line = string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"“{(line.Length > 60 ? line[..60].TrimEnd() + "…" : line)}”";
    }
}

/// <summary>
/// The front's word, on a call it makes for an assistant, that this is a method its tool was allowed. A part refuses an assistant's token without one (ADR-0006).
/// </summary>
public static class AssistantCall
{
    public const string Header = "X-Foyer-Assistant-Call";
    /// <summary>Where the request that runs the tool keeps it, for the clients the tool uses.</summary>
    public const string Item = "foyer.assistant-call";
}
