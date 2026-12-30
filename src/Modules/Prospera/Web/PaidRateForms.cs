using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>From an account's page: use the rate its interest shows, take that back, or stop being told.</summary>
internal static class PaidRateForms
{
    private const string AccountPage = "/prospera/accounts/{id:guid}";

    public static void MapPaidRateForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/accounts/{id:guid}/paid-rate/use", AccountPage, async (Guid id, [FromForm] uint version, [FromForm] string? offer, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UsePaidRateAsync(new() { AccountId = id.ToString(), Version = version, Offer = offer ?? "" }, ct);
            return Results.Redirect($"/prospera/accounts/{id}?paid=used#paid-rate");
        });

        app.MapForm("/prospera/accounts/{id:guid}/paid-rate/undo", AccountPage, async (Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UndoPaidRateAsync(new() { AccountId = id.ToString(), Version = version }, ct);
            return Results.Redirect($"/prospera/accounts/{id}?paid=undone#paid-rate");
        });

        app.MapForm("/prospera/accounts/{id:guid}/paid-rate/dismiss", AccountPage, async (Guid id, [FromForm] string? offer, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DismissPaidRateAsync(new() { AccountId = id.ToString(), Offer = offer ?? "" }, ct);
            return Results.Redirect($"/prospera/accounts/{id}?paid=dismissed#paid-rate");
        });
    }
}
