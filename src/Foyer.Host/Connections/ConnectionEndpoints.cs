using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Connections;

/// <summary>The connections page's posts, and where Microsoft sends someone back to.</summary>
internal static class ConnectionEndpoints
{
    public const string Page = "/connections";
    private const string Back = Page + "/microsoft-365/callback", Cookie = "foyer.connecting";

    public static void MapConnectionEndpoints(this WebApplication app)
    {
        app.MapPost(Page + "/home-assistant", ([FromForm] string? address, [FromForm] string? token, HomeClient api, CancellationToken ct) =>
            SayAsync(ConnectionStore.HomeAssistant, () => api.ConnectHomeAssistantAsync(address ?? "", token ?? "", ct), typed: address)).RequireAuthorization(Policies.Adult);

        app.MapPost(Page + "/microsoft-365", async Task<IResult> (HttpContext http, [FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
        {
            BeginMicrosoft365Response? begun = null;
            var said = await SayAsync(ConnectionStore.Microsoft365, async () => begun = await api.BeginMicrosoft365Async(Here(http), ct));
            if (begun is null) return said;
            http.Response.Cookies.Append(Cookie, begun.Handshake, Options());
            return Results.Redirect(begun.Address);
        });

        // A page: sent here by Microsoft, still signed in. What it brings is good only with this browser's cookie, for this person.
        app.MapGet(Back, async (HttpContext http, string? code, string? state, string? error, HomeClient api, CancellationToken ct) =>
        {
            var handshake = http.Request.Cookies[Cookie] ?? "";
            var answer = error is not null ? Results.LocalRedirect(Page + (error == "access_denied" ? "" : "?error=" + Uri.EscapeDataString("Microsoft didn't connect it. Try again.")))
                : await SayAsync(ConnectionStore.Microsoft365, () => api.FinishMicrosoft365Async(handshake, state ?? "", code ?? "", ct));
            // Only now: had the session run out, they come back here after signing in, and still need it.
            http.Response.Cookies.Delete(Cookie, Options());
            return answer;
        });

        app.MapPost(Page + "/test", ([FromForm] string id, HomeClient api, CancellationToken ct) => SayAsync(id, () => api.TestConnectionAsync(id, ct), "tested"));
        app.MapPost(Page + "/disconnect", ([FromForm] string id, HomeClient api, CancellationToken ct) => SayAsync(id, () => api.DisconnectAsync(id, ct), "gone"));
    }

    private static string Here(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{Back}";

    private static CookieOptions Options() => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = Page, MaxAge = TimeSpan.FromMinutes(15) };

    private static async Task<IResult> SayAsync(string id, Func<Task> ask, string done = "connected", string? typed = null)
    {
        try
        {
            await ask();
            return Results.LocalRedirect($"{Page}?done={done}&which={Uri.EscapeDataString(id)}");
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect($"{Page}?error={Uri.EscapeDataString(ex.Message)}{(typed is { Length: > 0 and <= 200 } ? "&address=" + Uri.EscapeDataString(typed) : "")}");
        }
    }
}
