using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Says what a payment to a card was for.</summary>
internal static class SettlingForms
{
    public static void MapSettlingForms(this IEndpointRouteBuilder app)
    {
        // A suggestion, or what is ticked.
        app.MapForm(SettlingText.Page + "/suggestion", SettlingText.Page, ChooseAsync);
        app.MapForm(SettlingText.Page + "/choose", SettlingText.Page, ChooseAsync);

        // Adds up what is ticked, for a browser that doesn't run the script.
        app.MapForm(SettlingText.Page + "/count", SettlingText.Page, (Guid id) => FormEndpoints.ShowPage());

        app.MapForm(SettlingText.Page + "/none", SettlingText.Page, async (Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SettlePurchasesAsync(new() { Id = id.ToString(), Version = version }, ct);
            return Results.Redirect(SharingText.Page);
        });

        app.MapForm(SettlingText.Page + "/undo", SettlingText.Page, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UndoSettlingAsync(id.ToString(), ct);
            return Results.Redirect(SharingText.Page);
        });
    }

    private static async Task<IResult> ChooseAsync(Guid id, [FromForm] uint version, [FromForm] string[]? ids, ProsperaApiClient api, CancellationToken ct)
    {
        // Nothing ticked isn't the same as saying it was for nothing in particular.
        if (ids is not { Length: > 0 }) throw new ApiPreconditionException("Tick at least one purchase.");
        await api.SettlePurchasesAsync(new() { Id = id.ToString(), Version = version, TransactionIds = { ids } }, ct);
        // Where the next one waits.
        return Results.Redirect(SharingText.Page + "#waiting");
    }
}
