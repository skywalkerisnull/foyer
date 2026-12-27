namespace Prospera.Server.Web;

/// <summary>
/// Where Prospera is within Foyer. Pages, links and forms write their whole address, so that a search finds them; this is for what has to
/// know where that begins.
/// </summary>
internal static class ProsperaAddress
{
    /// <summary>Foyer sends this address itself on to the first tab, so no page is at it.</summary>
    public const string Root = "/" + ProsperaModule.Id;

    public const string Home = Root + "/overview";

    /// <summary>An address without its first piece, as the module's own routes are given: Foyer adds that.</summary>
    public static string Within(string address) =>
        address.StartsWith(Root + "/", StringComparison.Ordinal) ? address[Root.Length..] : throw new ArgumentException($"{address} isn't one of Prospera's addresses.", nameof(address));
}
