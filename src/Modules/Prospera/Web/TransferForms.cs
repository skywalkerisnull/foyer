using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of /transfers. Each goes back to the page of transfers that was shown.</summary>
internal static class TransferForms
{
    private const string Page = TransfersAsked.Page;

    public static void MapTransferForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/transfers/link/{outId}/{inId}", Page, async (HttpContext context, string outId, string inId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var linked = await api.LinkTransferAsync(new() { OutId = outId, InId = inId }, ct);
            return Back(context, 1, linked.Followed);
        });

        app.MapForm("/prospera/transfers/link-clear", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, await api.LinkUnambiguousTransfersAsync(ct)));

        app.MapForm("/prospera/transfers/link-sure", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, lot: await api.LinkLearntTransfersAsync(oneSide: false, ct)));

        app.MapForm("/prospera/transfers/mark-sure", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, lot: await api.LinkLearntTransfersAsync(oneSide: true, ct)));

        app.MapForm("/prospera/transfers/undo-lot", Page, async (HttpContext context, [FromForm] string? token, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, undone: await api.UndoLinkedLotAsync(token ?? "", ct)));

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
    private static IResult Back(HttpContext context, int? linked = null, LinkedLot? lot = null, int? undone = null) => Results.Redirect(LocalUrl.Safe(
        context.Request.IsFromPanel() ? Page + context.Request.QueryString : TransfersAsked.Of(context.Request.Query).Url(linked, lot, undone)));
}
