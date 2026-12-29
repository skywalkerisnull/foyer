using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of /transfers. Each goes back to the page of transfers that was shown.</summary>
internal static class TransferForms
{
    private const string Page = TransfersAsked.Page;

    public static void MapTransferForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/transfers/link/{outId}/{inId}", Page, async (HttpContext context, string outId, string inId,
            [FromForm(Name = "onward_out")] string? onwardOut, [FromForm(Name = "onward_in")] string? onwardIn, ProsperaApiClient api, CancellationToken ct) =>
        {
            // Where the money only stopped on its way, the two transfers are one question.
            var onward = string.IsNullOrEmpty(onwardOut) || string.IsNullOrEmpty(onwardIn) ? null : new TransactionPair { OutId = onwardOut, InId = onwardIn };
            var linked = await api.LinkTransferAsync(new() { OutId = outId, InId = inId, Onward = onward }, ct);
            return Back(context, onward is null ? 1 : 2, linked.Followed);
        });

        app.MapForm("/prospera/transfers/link-clear", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, await api.LinkUnambiguousTransfersAsync(ct)));

        app.MapForm("/prospera/transfers/link-sure", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, lot: await api.LinkLearntTransfersAsync(oneSide: false, ct)));

        app.MapForm("/prospera/transfers/mark-sure", Page, async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
            Back(context, lot: await api.LinkLearntTransfersAsync(oneSide: true, ct)));

        // Ticks all from one sender where no script does. Only the page again, so nothing is zeroed out.
        app.MapForm("/prospera/transfers/tick-all", Page, (HttpContext _) => FormEndpoints.ShowPage(), changes: false);

        app.MapForm("/prospera/transfers/zero-out", Page, async (HttpContext context, IFormCollection form, [FromForm] string[]? pairs, ProsperaApiClient api, CancellationToken ct) =>
        {
            // From the button that ticks, whichever address it was sent to.
            if (form.ContainsKey("tick") || form.ContainsKey("untick")) return FormEndpoints.ShowPage();
            // Each tick is what left and what came in.
            var chosen = (pairs ?? []).Select(p => p.Split(':')).Where(p => p.Length == 2).Select(p => new TransactionPair { OutId = p[0], InId = p[1] }).ToList();
            if (chosen.Count == 0) throw new ApiValidationException("Tick at least one.", new Dictionary<string, string>());
            return Back(context, aside: await api.SetStraightThroughAsync(chosen, ct));
        });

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
    private static IResult Back(HttpContext context, int? linked = null, LinkedLot? lot = null, int? undone = null, SetStraightThroughResponse? aside = null) => Results.Redirect(LocalUrl.Safe(
        context.Request.IsFromPanel() ? Page + context.Request.QueryString : TransfersAsked.Of(context.Request.Query).Url(linked, lot, undone, aside)));
}
