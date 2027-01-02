using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Foyer.Host.Home;

/// <summary>An address that's no home's: it says whether the container is running, and nothing of anyone.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class NoHomeAttribute : Attribute;

/// <summary>An address that works whichever home is open, or none: choosing one, and the way out.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class AnyHomeAttribute : Attribute;

/// <summary>
/// Says which home a request is for (<see cref="CurrentHome"/>), before anything else is done with it. At the front it's the home of whoever signed in, in their closed session or their signed
/// token; while there's only one home, that one. A call of Foyer's own is for the home its proof names, and a part's own container answers only those: it isn't told the home any other way.
/// What the page itself says is compared later (<see cref="SamePage"/>), and never used here.
/// </summary>
internal sealed class HomeGate(RequestDelegate next, Homes homes, AccountHomes accounts, KeptSignIns sessions, OwnCall own, ModuleSet modules, BuildId build)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<NoHomeAttribute>() is not null)
        {
            await next(context);
            return;
        }

        Guid? home;
        if (own.Home(context.Request.Headers[OwnCall.Header]) is { } said) home = homes.Has(said) ? said : null;
        else if (!modules.IsFront && !IsFromTheVersionBefore(context.Request)) home = null;
        else if (homes.Told(context.Request) is { } told) home = told;
        else
        {
            await OfSignInAsync(context);
            return;
        }

        if (home is not { } its)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var _ = CurrentHome.Be(its);
        await next(context);
    }

    /// <summary>Several homes, and whoever asks is outside: by their sign-in.</summary>
    private async Task OfSignInAsync(HttpContext context)
    {
        var token = AuthSetup.SchemeOf(context.Request) == JwtBearerDefaults.AuthenticationScheme;
        if (!token) sessions.BeforeCookies(context);
        // A token is looked at whole first. A session's ticket can't have been changed, and whether it has ended is seen as it's read again.
        var (signedIn, home) = token ? ((await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme)).Succeeded, AccountHomes.Noted(context)) : accounts.OfSession(context);
        if (home is { } its)
        {
            using var _ = CurrentHome.Be(its);
            // For the worker, which keeps pages by home.
            if (!token) context.Response.OnStarting(() =>
            {
                context.Response.Headers[SamePage.Header] = homes.NameOnDevices(its, context.User);
                return Task.CompletedTask;
            });
            await next(context);
            return;
        }

        if (!signedIn || context.GetEndpoint()?.Metadata.GetMetadata<AnyHomeAttribute>() is not null)
        {
            // Signed out there's no home to show anything of, and no page but the way in and a few words.
            if (!token && context.GetEndpoint() is { } at && HomelessPages.Instead(context, at) is { } page) await page.ExecuteAsync(context);
            else await next(context);
            return;
        }

        await HomelessPages.ChooseAsync(context, token);
    }

    /// <summary>
    /// Passed on by a front of another version, as for the moments of a deploy. Those from before this don't say the home, and had only the one.
    /// One of this version that didn't say it is refused: it should have. To be taken out once no version before this one is run beside another.
    /// </summary>
    private bool IsFromTheVersionBefore(HttpRequest request) => homes.OnlyOne && !request.Headers.ContainsKey(OwnCall.Header) && Pipeline.BuildOf(request.HttpContext, build) != build.Value;
}
