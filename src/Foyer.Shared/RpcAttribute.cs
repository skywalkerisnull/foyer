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

/// <summary>A tool that waits for the person's yes each time, in Foyer: what can't be undone, or leaves the house.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AsksFirstAttribute : Attribute
{
    /// <summary>
    /// A method of the same class that says what it would do to what, so the person isn't shown an id: it takes the call's arguments
    /// (<c>IReadOnlyDictionary&lt;string, JsonElement&gt;</c>) and a token, and answers with a few words. Its own <see cref="RpcAttribute"/> says what it reads.
    /// </summary>
    public string? Says { get; init; }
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
