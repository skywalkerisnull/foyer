using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Prospera.Server.Auth;

namespace Prospera.Server.Web;

/// <summary>
/// What happens once a session has ended. Opening a page signs in again and returns to it. A form post or an htmx request does
/// nothing, signs in, and returns to the form's page, which then says that the change wasn't saved.
/// </summary>
internal static class SignInAgain
{
    /// <summary>Remembers, across the sign-in, that a change was lost. It says only that.</summary>
    private const string LostChangeCookie = "prospera.lost-change";

    public static async Task StartAsync(HttpContext context)
    {
        var page = FormPage.Of(context);
        if (context.Request.IsHtmx() || !HttpMethods.IsGet(context.Request.Method))
        {
            context.Response.Cookies.Append(LostChangeCookie, "1", CookieOptions(context));
        }

        if (context.Request.IsHtmx())
        {
            // A script can't follow the provider's sign-in, so the browser opens the page, which starts it.
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.GoTo(page);
            return;
        }

        await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = page });
    }

    /// <summary>Whether a change was lost before this sign-in. True once.</summary>
    public static bool TakeLostChange(HttpContext context)
    {
        if (!context.Request.Cookies.ContainsKey(LostChangeCookie)) return false;
        context.Response.Cookies.Delete(LostChangeCookie, CookieOptions(context));
        return true;
    }

    /// <summary>Ends the session here and at the provider.</summary>
    public static async Task SignOutAsync(HttpContext context)
    {
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/" });
    }

    private static CookieOptions CookieOptions(HttpContext context) => new()
    {
        MaxAge = TimeSpan.FromMinutes(10),
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = context.Request.IsHttps,
        IsEssential = true,
    };
}

/// <summary>
/// Takes form posts, htmx requests and pages fetched by a script whose session has ended, between authentication and authorization. Pages that are opened
/// go on to authorization, which signs in again by itself.
/// </summary>
internal sealed class EndedSessionMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity is { IsAuthenticated: true }
            || AuthSetup.IsApiRequest(context.Request)
            || context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
            || (HttpMethods.IsGet(context.Request.Method) && !context.Request.IsHtmx() && !context.Request.IsFetchedPage()))
        {
            return next(context);
        }

        if (context.Request.IsFetchedPage())
        {
            // No change is lost. If the page is wanted, the browser opens it, which signs in.
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        // Signing out needs no session: end what is left of it, at the provider too.
        return context.Request.Path == "/signout" ? SignInAgain.SignOutAsync(context) : SignInAgain.StartAsync(context);
    }
}
