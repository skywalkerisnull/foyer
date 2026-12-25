using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;

namespace Prospera.Server.Web;

/// <summary>Non-page endpoints of the web front end: htmx fragments and plain form posts.</summary>
internal static class WebEndpoints
{
    public static void MapWebEndpoints(this WebApplication app)
    {
        // Ends the session here and at the provider. The form parameter is what makes it antiforgery-checked. Any sign-in may,
        // with the role or without.
        app.MapPost("/signout", async (HttpContext context, [FromForm] string? _) =>
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await context.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" });
        }).RequireAuthorization(p => p.RequireAuthenticatedUser());
    }
}
