using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;

namespace Foyer.Host.Home;

/// <summary>Writes the home a form was drawn for into the token against forged ones. Every form has that already, and nobody can change what's in it, so no form can leave its home out.</summary>
internal sealed class HomeInForms : IAntiforgeryAdditionalDataProvider
{
    private const string Said = "foyer.form.home";

    public string GetAdditionalData(HttpContext context) => CurrentHome.IdOrNone?.ToString("N") ?? "";

    /// <summary>Only noted: it's <see cref="SamePage"/> that compares it, and says why in words.</summary>
    public bool ValidateAdditionalData(HttpContext context, string additionalData)
    {
        context.Items[Said] = additionalData;
        return true;
    }

    /// <summary>The home of a form whose token is a good one, and empty for one drawn in none. Null when its token isn't good, which is refused elsewhere.</summary>
    public static async Task<string?> OfAsync(HttpContext context, IAntiforgery antiforgery) =>
        IsTooBig(context) ? null : await IsGoodAsync(context, antiforgery) && context.Items.TryGetValue(Said, out var said) ? said as string : null;

    /// <summary>Not read here: it has its own answer (UseTooBig).</summary>
    private static bool IsTooBig(HttpContext context) => context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { MaxRequestBodySize: { } most } && context.Request.ContentLength > most;

    private static async Task<bool> IsGoodAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            return await antiforgery.IsRequestValidAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            // The form couldn't be read.
            return false;
        }
    }
}

/// <summary>
/// One browser has one home open at a time, and a page left open may be of another (ADR-0028, section 1). Each page says which home it was drawn for with everything it asks, and here that's compared
/// with the sign-in's. If it's another, or isn't said, nothing is read or done. It decides nothing else: whose rows are read was said by <see cref="HomeGate"/>. Where there's one home it does nothing.
/// </summary>
internal sealed class SamePage(RequestDelegate next, Homes homes, ModuleSet modules, IAntiforgery antiforgery)
{
    /// <summary>From js/offline.js with all that htmx and every script asks. Also in each answer, for the worker.</summary>
    public const string Header = "X-Foyer-Home";
    /// <summary>The same in a live connection's address, which can have no header.</summary>
    public const string Query = "foyer-home";

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (homes.OnlyOne || CurrentHome.IdOrNone is not { } open || context.User.Identity?.IsAuthenticated != true || AuthSetup.SchemeOf(request) != CookieAuthenticationDefaults.AuthenticationScheme
            || context.GetEndpoint()?.Metadata.GetMetadata<AnyHomeAttribute>() is not null)
        {
            await next(context);
            return;
        }

        var said = request.Headers[Header].ToString() is { Length: > 0 } header ? header : AuthSetup.IsHubRequest(request) ? request.Query[Query].ToString() : "";
        if (said.Length == 0 && IsPosted(request))
        {
            // Where the form is read, its token is: a part in another container does this for its own.
            var elsewhere = PartGate.PartOf(request.Path, modules) is { } part && modules.Remote.ContainsKey(part);
            // One without a token says no home, and is refused like any other that doesn't. One with a token that isn't good is refused for that, as always.
            var drawn = elsewhere ? null : context.GetEndpoint()?.Metadata.GetMetadata<IAntiforgeryMetadata>() is { RequiresValidation: true } ? await HomeInForms.OfAsync(context, antiforgery) : "";
            if (drawn is null || context.GetEndpoint() is null)
            {
                await next(context);
                return;
            }

            said = drawn;
        }
        // What anybody may have, signed in or not, is nobody's home's: files, and what the browser asks for by itself.
        else if (said.Length == 0 && (!IsFromAPage(request) || context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null))
        {
            await next(context);
            return;
        }

        if (Guid.TryParse(said, out var page) && page == open) await next(context);
        else await HomelessPages.OtherHomeAsync(context, open, page);
    }

    /// <summary>A form sent by the browser itself, which puts no header on it.</summary>
    private static bool IsPosted(HttpRequest request) => HttpMethods.IsPost(request.Method) && request.HasFormContentType && !IsScripts(request);

    /// <summary>
    /// A page of ours is asking, and has to say which home it's of. What's left is somebody going to an address, which is for the home that's open, and a picture or a file in a page, which a browser
    /// asks for by itself: that's found by its id.
    /// </summary>
    private static bool IsFromAPage(HttpRequest request) => !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) || AuthSetup.IsHubRequest(request) || IsScripts(request);

    /// <remarks>Somebody going to an address through js/sw.js says "same-origin", and no script of ours does.</remarks>
    private static bool IsScripts(HttpRequest request) => request.Headers.ContainsKey("HX-Request") || request.Headers.ContainsKey(BeforeReplaced.Live) || request.Headers.ContainsKey(SentChanges.Header)
        || request.Headers["Sec-Fetch-Mode"].ToString() is "cors" or "websocket";
}
