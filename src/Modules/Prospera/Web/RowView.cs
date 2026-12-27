namespace Prospera.Server.Web;

/// <summary>
/// The older addresses of what is now a transaction's own panel: /transactions with <c>edit=id</c> and the like. Links on other pages
/// and people's bookmarks still have them, and /transactions sends each on.
/// </summary>
public static class RowView
{
    public const string Edit = "edit";

    /// <summary>The panel that such a query means, with the filters it has; null when it means none.</summary>
    public static string? PanelOf(IQueryCollection query)
    {
        foreach (var (kind, panel) in new[] { ("find", "/transfer"), ("split", "/split"), (Edit, ""), ("choose", "") })
        {
            if (Guid.TryParse(query[kind].FirstOrDefault(), out var id)) return $"/prospera/transactions/{id}{panel}{TransactionFilter.Of(query).Url()["/prospera/transactions".Length..]}";
        }

        return null;
    }
}
