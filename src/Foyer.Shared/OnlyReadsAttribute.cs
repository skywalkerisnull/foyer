namespace Foyer;

/// <summary>
/// On a page, an API's method or an address that's posted to: it changes nothing that's recorded, or has to work all the same, so it's there for a home that may only look (docs/design/homes-apart.md, 12a).
/// Everything else that isn't a GET is refused there. A page may have it that does all its work through the API, which refuses by itself.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class OnlyReadsAttribute(string why) : Attribute
{
    public string Why { get; } = why;
}
