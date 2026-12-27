namespace Prospera.Server.Web;

/// <summary>The forms of /transfers. Each goes back to the page of transfers that was shown.</summary>
internal static class TransferForms
{
    private const string Page = TransfersAsked.Page;

    public static void MapTransferForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/transfers/link/{outId}/{inId}", Page, async (HttpContext context, string outId, string inId, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.LinkTransferAsync(new() { OutId = outId, InId = inId }, ct);
            return Back(context, 1);
        });

        app.MapForm("/prospera/transfers/link-clear", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, await api.LinkUnambiguousTransfersAsync(ct)));

        // The same, for one whose other side is missing.
        app.MapForm("/prospera/transfers/{id}/undo-missing", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnlinkTransferAsync(id, ct);
            return Back(context);
        });

        app.MapForm("/prospera/transfers/{id}/unlink", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UnlinkTransferAsync(id, ct);
            return Back(context);
        });
    }

    /// <summary>The page of transfers that was shown. A panel goes back to it exactly as it was.</summary>
    private static IResult Back(HttpContext context, int? linked = null) => Results.Redirect(LocalUrl.Safe(
        context.Request.IsFromPanel() ? Page + context.Request.QueryString : TransfersAsked.Of(context.Request.Query).Url(linked)));
}
