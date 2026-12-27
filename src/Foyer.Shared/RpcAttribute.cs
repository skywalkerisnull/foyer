namespace Foyer;

/// <summary>The API methods an assistant's tool covers. A test fails when one has no tool, so an assistant can always do what the app can.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RpcAttribute(params string[] names) : Attribute
{
    public IReadOnlyList<string> Names { get; } = names;
}
