using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Home;

/// <summary>Foyer's own small form posts: each saves, then goes to a page. A person's form is its page's own (PersonEdit).</summary>
internal static class HomeEndpoints
{
    public const string ThemeCookie = "foyer.theme";

    public static void MapHomeEndpoints(this WebApplication app)
    {
        app.MapPost("/people/remove", async ([FromForm] string id, HomeClient api, CancellationToken ct) =>
        {
            await api.RemoveAsync(id, ct);
            return Results.LocalRedirect("/people");
        }).RequireAuthorization(Policies.Adult);

        app.MapPost("/settings/part", async ([FromForm] string id, [FromForm] bool? on, [FromForm] string? who, HomeClient api, CancellationToken ct) =>
        {
            await api.SetPartAsync(id, on ?? false, who == "adults", ct);
            return Results.LocalRedirect("/settings");
        }).RequireAuthorization(Policies.Adult);

        app.MapPost("/theme", ([FromForm] string? theme, HttpContext http) =>
        {
            if (theme is "light" or "dark")
            {
                http.Response.Cookies.Append(ThemeCookie, theme, new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax });
            }
            else
            {
                http.Response.Cookies.Delete(ThemeCookie);
            }

            return Results.LocalRedirect(Uri.TryCreate(http.Request.Headers.Referer, UriKind.Absolute, out var from) && from.Authority == http.Request.Host.Value ? from.PathAndQuery : "/");
        });

        app.MapPost("/signout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" });
        });

        // The number on the bell. The page doesn't wait for it.
        app.MapGet("/attention/count", async (PartsGateway gateway, HttpContext http, CancellationToken ct) =>
            (await gateway.AttentionAsync(http.User, ct)).Sum(p => p.Answer?.Count ?? 0) is > 0 and var n ? Results.Content($"<b>{n}<span class=\"unseen\"> waiting</span></b>", "text/html") : Results.Content("", "text/html"));

        app.MapGet("/manifest.webmanifest", (Assets assets) => Results.Json(new
        {
            name = "Foyer", short_name = "Foyer", id = "/", start_url = "/", scope = "/", display = "standalone", background_color = "#f3f5f4", theme_color = "#f3f5f4",
            icons = new object[]
            {
                new { src = assets.Url("/_foyer/icons/icon-192.png"), sizes = "192x192", type = "image/png" },
                new { src = assets.Url("/_foyer/icons/icon-512.png"), sizes = "512x512", type = "image/png" },
                new { src = assets.Url("/_foyer/icons/icon-maskable.png"), sizes = "512x512", type = "image/png", purpose = "maskable" },
            },
        }, contentType: "application/manifest+json")).AllowAnonymous();
    }
}
