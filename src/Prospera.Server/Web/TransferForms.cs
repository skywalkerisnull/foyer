using System.Globalization;

namespace Prospera.Server.Web;

/// <summary>The forms of /transfers. Each goes back to the month that was shown.</summary>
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

        app.MapForm("/transfers/{id}/unlink", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnlinkTransferAsync(id, ct);
            return Back(context);
        });
    }

    /// <summary>The page's address for a month, <c>2026-12</c>; null for this one.</summary>
    public static string Url(string? month, int? linked = null)
    {
        string[] query = [month is null ? "" : "month=" + Uri.EscapeDataString(month), linked is { } count ? "linked=" + count.ToString(CultureInfo.InvariantCulture) : ""];
        var given = string.Join('&', query.Where(q => q.Length > 0));
        return given.Length == 0 ? Page : $"{Page}?{given}";
    }

    private static IResult Back(HttpContext context, int? linked = null) => Results.Redirect(Url(context.Request.Query["month"].FirstOrDefault(), linked));
}
