using System.Globalization;

namespace Prospera.Server.Web;

/// <summary>The forms of /transfers. Each goes back to the page of transfers that was shown.</summary>
internal static class TransferForms
{
    private const string Page = "/transfers";

    public static void MapTransferForms(this WebApplication app)
    {
        app.MapForm("/transfers/link/{outId}/{inId}", Page, async (HttpContext context, string outId, string inId, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.LinkTransferAsync(new() { OutId = outId, InId = inId }, ct);
            return Back(context, 1);
        });

        app.MapForm("/transfers/link-clear", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, await api.LinkUnambiguousTransfersAsync(ct)));

        // The same, from the list of those whose other side is missing: a page has one form for each address.
        app.MapForm("/transfers/{id}/undo-missing", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnlinkTransferAsync(id, ct);
            return Back(context);
        });

        app.MapForm("/transfers/{id}/unlink", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnlinkTransferAsync(id, ct);
            return Back(context);
        });
    }

    /// <summary>The address of a page of confirmed transfers; null for the newest.</summary>
    public static string Url(string? pageToken, int? linked = null)
    {
        string[] query = [string.IsNullOrEmpty(pageToken) ? "" : "page_token=" + Uri.EscapeDataString(pageToken), linked is { } count ? "linked=" + count.ToString(CultureInfo.InvariantCulture) : ""];
        var given = string.Join('&', query.Where(q => q.Length > 0));
        return given.Length == 0 ? Page : $"{Page}?{given}";
    }

    private static IResult Back(HttpContext context, int? linked = null) => Results.Redirect(Url(context.Request.Query["page_token"].FirstOrDefault(), linked));
}
