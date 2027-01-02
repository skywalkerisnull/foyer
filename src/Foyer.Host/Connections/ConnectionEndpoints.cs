using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Connections;

/// <summary>The connections page's posts, and where a service sends someone back to.</summary>
internal static class ConnectionEndpoints
{
    public const string Page = "/connections";
    private const string Cookie = "foyer.connecting";

    public static void MapConnectionEndpoints(this WebApplication app)
    {
        app.MapPost(Page + "/home-assistant", ([FromForm] string? address, [FromForm] string? token, HomeClient api, CancellationToken ct) =>
            SayAsync(ConnectionStore.HomeAssistant, () => api.ConnectHomeAssistantAsync(address ?? "", token ?? "", ct), typed: address)).RequireAuthorization(Policies.Adult);

        MapAgreeing(app, ConnectionStore.Microsoft365, "Microsoft",
            async (api, returnTo, ct) => await api.BeginMicrosoft365Async(returnTo, ct) is var b ? (b.Address, b.Handshake) : default,
            (api, handshake, state, code, ct) => api.FinishMicrosoft365Async(handshake, state, code, ct));
        MapAgreeing(app, ConnectionStore.Google, "Google",
            async (api, returnTo, ct) => await api.BeginGoogleAsync(returnTo, ct) is var b ? (b.Address, b.Handshake) : default,
            (api, handshake, state, code, ct) => api.FinishGoogleAsync(handshake, state, code, ct));

        app.MapPost(Page + "/test", ([FromForm] string id, HomeClient api, CancellationToken ct) => SayAsync(id, () => api.TestConnectionAsync(id, ct), "tested"));
        app.MapPost(Page + "/disconnect", ([FromForm] string id, HomeClient api, CancellationToken ct) => SayAsync(id, () => api.DisconnectAsync(id, ct), "gone")).WithMetadata(new OnlyReadsAttribute("Who may look is never kept from them."));
    }

    /// <summary>There to agree to it, and back.</summary>
    private static void MapAgreeing(WebApplication app, string service, string company,
        Func<HomeClient, string, CancellationToken, Task<(string Address, string Handshake)>> begin, Func<HomeClient, string, string, string, CancellationToken, Task> finish)
    {
        string there = $"{Page}/{service}", back = there + "/callback";
        app.MapPost(there, async Task<IResult> (HttpContext http, [FromForm] IFormCollection _, HomeClient api, CancellationToken ct) =>
        {
            (string Address, string Handshake) begun = default;
            var said = await SayAsync(service, async () => begun = await begin(api, $"{http.Request.Scheme}://{http.Request.Host}{back}", ct));
            if (begun.Address is null) return said;
            http.Response.Cookies.Append(Cookie, begun.Handshake!, Options());
            // Microsoft is the sign-in provider, which the content policy lets a form lead to.
            if (service == ConnectionStore.Microsoft365) return Results.Redirect(begun.Address);
            http.Response.Headers.CacheControl = "no-store";
            return new RazorComponentResult<Components.Onward>(new { To = begun.Address, Company = company });
        });

        // A page: sent here by the service, still signed in. What it brings is good only with this browser's cookie, for this person.
        app.MapGet(back, async (HttpContext http, string? code, string? state, string? error, HomeClient api, CancellationToken ct) =>
        {
            var handshake = http.Request.Cookies[Cookie] ?? "";
            var answer = error is not null ? Results.LocalRedirect(Page + (error == "access_denied" ? "" : "?error=" + Uri.EscapeDataString($"{company} didn't connect it. Try again.")))
                : await SayAsync(service, () => finish(api, handshake, state ?? "", code ?? "", ct), there: "/calendar/calendars");
            // Only now: had the session run out, they come back here after signing in, and still need it.
            http.Response.Cookies.Delete(Cookie, Options());
            return answer;
        });
    }

    private static CookieOptions Options() => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = Page, MaxAge = TimeSpan.FromMinutes(15) };

    /// <param name="there">Where to go when it went well, rather than back to the connections.</param>
    private static async Task<IResult> SayAsync(string id, Func<Task> ask, string done = "connected", string? typed = null, string there = Page)
    {
        try
        {
            await ask();
            return Results.LocalRedirect($"{there}?done={done}&which={Uri.EscapeDataString(id)}");
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect($"{Page}?error={Uri.EscapeDataString(ex.Message)}{(typed is { Length: > 0 and <= 200 } ? "&address=" + Uri.EscapeDataString(typed) : "")}");
        }
    }
}
