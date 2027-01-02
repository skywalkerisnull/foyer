using Foyer.Host.Home;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.ClosingHome;

/// <summary>What the two pages press.</summary>
internal static class ClosingHomeEndpoints
{
    public const string Close = "/settings/close";

    public static void MapClosingHomeEndpoints(this WebApplication app)
    {
        app.MapPost(Close, ([FromForm] IFormCollection form, HomeClient api, CancellationToken ct) => PressAsync(() => api.CloseHomeAsync(form["sure"] == "true", ct), ClosedGate.Page, Close)).RequireAuthorization(Policies.Adult);
        app.MapPost(ClosedGate.Page + "/open", ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) => PressAsync(() => api.OpenHomeAgainAsync(ct), "/", ClosedGate.Page)).RequireAuthorization(Policies.Adult).WithMetadata(new WhileClosedAttribute());
    }

    private static async Task<IResult> PressAsync(Func<Task> press, string to, string back)
    {
        try
        {
            await press();
            return Results.LocalRedirect(to);
        }
        catch (ApiValidationException e)
        {
            return Results.LocalRedirect($"{back}?error={Uri.EscapeDataString(e.Message)}");
        }
    }
}
