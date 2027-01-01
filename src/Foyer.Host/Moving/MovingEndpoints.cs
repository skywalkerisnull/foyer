using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Moving;

/// <summary>The moving pages' presses. What's typed is saved by the page itself, so that it's still there when something's wrong with it.</summary>
internal static class MovingEndpoints
{
    public const string Page = "/moving", Preview = "/moving/preview";

    public static void MapMovingEndpoints(this WebApplication app)
    {
        app.MapPost("/moving/cancel", ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) => PressAsync(Page, Page + "?said=cancelled", () => api.CancelMoveAsync(ct))).RequireAuthorization(Policies.Adult);
        app.MapPost("/moving/switch", ([FromForm] string id, [FromForm] string to, HomeClient api, CancellationToken ct) => PressAsync(Preview, Page, () => api.SwitchMoveAsync(id, to, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost("/moving/take-back", ([FromForm] string id, HomeClient api, CancellationToken ct) => PressAsync(Page, Page + "?said=back", () => api.TakeBackMoveAsync(id, ct))).RequireAuthorization(Policies.Adult);
    }

    private static async Task<IResult> PressAsync(string from, string then, Func<Task> press)
    {
        try
        {
            await press();
            return Results.LocalRedirect(then);
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect(from + "?error=" + Uri.EscapeDataString(ex.Message));
        }
    }
}
