using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Prospera.Server.Web;

/// <summary>
/// What a page does when the API answers no. A rejected token (expired, revoked) drops the session and signs in again, a
/// forbidden call shows the denied page, and something that doesn't exist shows the not-found page.
/// </summary>
internal sealed class ApiFailureMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ApiUnauthorizedException) when (!context.Response.HasStarted)
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await SignInAgain.StartAsync(context);
        }
        catch (ApiForbiddenException) when (!context.Response.HasStarted)
        {
            context.Response.GoTo("/denied");
        }
        catch (ApiNotFoundException) when (!context.Response.HasStarted)
        {
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    }
}
