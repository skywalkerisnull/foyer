using System.Security.Claims;
using Foyer.Host.Auth;
using Foyer.Host.Components.Choosing;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Home;

/// <summary>Choosing a home and switching to another (ADR-0028, section 1), and what's said where there's none to show. Never a home's name to somebody who isn't in it.</summary>
internal static class HomelessPages
{
    public const string Page = "/homes", Switch = "/homes/switch", At = "/homes/at";
    /// <summary>Goes before the names of a form's own fields while it waits to be sent again.</summary>
    public const string Kept = "kept.";
    /// <summary>On the refusal of a page of another home, for js/offline.js: no other 409 is one.</summary>
    public const string Header = "X-Foyer-Other-Home";

    /// <summary>A page that anyone may see, where no home is open: a few words in its place, as the frame around it is a home's.</summary>
    public static IResult? Instead(HttpContext context, Endpoint at)
    {
        if (at.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type is not { } page || at.Metadata.GetMetadata<IAllowAnonymous>() is null) return null;
        var (heading, words, go) = page == typeof(Components.Pages.Denied)
            ? context.Request.Query.ContainsKey("unfinished") ? ("That sign-in didn't finish", "It may have taken too long, or come back in a different browser.", "Sign in again") : ("That isn't open to you", "Your sign-in isn't set up for Foyer.", "Go to Foyer")
            : ("That didn't work", "Nothing was changed.", "Go to Foyer");
        return new RazorComponentResult<FewWords>(new { Heading = heading, Words = words, Go = go }) { StatusCode = context.Response.StatusCode };
    }

    /// <summary>Signed in, with no home open: a page goes to the choice, and anything else is told.</summary>
    public static async Task ChooseAsync(HttpContext context, bool token)
    {
        const string Words = "This sign-in is in more than one home, or in none. Use one that's for a single home.";
        var (request, response) = (context.Request, context.Response);
        if (request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true)
        {
            response.ContentType = "application/grpc";
            response.Headers["grpc-status"] = ((int)Grpc.Core.StatusCode.PermissionDenied).ToString(System.Globalization.CultureInfo.InvariantCulture);
            response.Headers["grpc-message"] = Uri.EscapeDataString(Words);
            return;
        }

        if (token || AuthSetup.IsHubRequest(request))
        {
            WhoGate.NoErrorPage(context);
            response.StatusCode = StatusCodes.Status403Forbidden;
            await response.WriteAsJsonAsync(new { code = (int)Grpc.Core.StatusCode.PermissionDenied, message = Words, details = Array.Empty<object>() });
            return;
        }

        if (request.Headers.ContainsKey(SentChanges.Header))
        {
            // It waits on the phone until a home is open.
            WhoGate.NoErrorPage(context);
            response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var ask = QueryHelpers.AddQueryString(Page, "to", ComeBack.AfterSignIn(context));
        if (request.Headers.ContainsKey("HX-Request") || ComeBack.IsFragment(request.Path) || request.Headers.ContainsKey(BeforeReplaced.Live))
        {
            WhoGate.NoErrorPage(context);
            response.StatusCode = StatusCodes.Status403Forbidden;
            if (!ComeBack.IsFragment(request.Path)) response.Headers["HX-Redirect"] = ask;
            return;
        }

        response.Redirect(ask);
    }

    /// <summary>What a page of another home asked for isn't read or done. A script is told which home is open and which the page was of. A form sent without one comes back with what was typed.</summary>
    public static async Task OtherHomeAsync(HttpContext context, Guid open, Guid page)
    {
        var (request, response) = (context.Request, context.Response);
        var theirs = await context.RequestServices.GetRequiredService<AccountHomes>().OfAsync(context.User, context.RequestAborted);
        var (now, was) = (theirs.FirstOrDefault(h => h.Id == open), theirs.FirstOrDefault(h => h.Id == page));
        WhoGate.NoErrorPage(context);
        response.Headers[Header] = "1";
        // So that nothing a browser keeps of this answer is ever shown for another.
        response.Headers.CacheControl = "no-store";
        if (!RequestLimits.IsPage(request) || !HttpMethods.IsPost(request.Method) || !request.HasFormContentType)
        {
            response.StatusCode = StatusCodes.Status409Conflict;
            await response.WriteAsJsonAsync(new { now, page = was });
            return;
        }

        var form = await request.ReadFormAsync(context.RequestAborted);
        await new RazorComponentResult<OtherHome>(new
        {
            // Made here: AntiforgeryToken writes nothing in a page shown before its address is reached.
            Token = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context).RequestToken,
            Now = now?.Name ?? "another home", Was = was, Action = (request.Path + request.QueryString).ToString(), Back = ComeBack.To(context), Files = form.Files.Any(f => f.Length > 0),
            Typed = (IReadOnlyList<KeyValuePair<string, string>>)[.. form.Where(f => f.Key != "__RequestVerificationToken").SelectMany(f => f.Value.Select(v => KeyValuePair.Create(f.Key, v ?? "")))],
        }) { StatusCode = StatusCodes.Status409Conflict }.ExecuteAsync(context);
    }

    public static void MapHomes(this WebApplication app)
    {
        var anyone = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        var homes = app.MapGroup("").RequireAuthorization(anyone).WithMetadata(new AnyHomeAttribute(), new BeforeSayingWhoAttribute());
        homes.MapGet(Page, async (HttpContext http, AccountHomes accounts, Homes here, string? to, CancellationToken ct) =>
        {
            // With one home there's nothing to choose, and no such page.
            if (here.OnlyOne) return Results.NotFound();
            var theirs = await accounts.OfAsync(http.User, ct);
            return theirs is [var only] && only.Id == CurrentHome.IdOrNone ? Results.LocalRedirect(Ours(to)) : Asks(theirs, null, to);
        });
        // Where a notice or a link of a home leads that may not be the one that's open.
        homes.MapGet(At, async (HttpContext http, AccountHomes accounts, Homes here, Guid? home, string? to, CancellationToken ct) =>
        {
            if (here.OnlyOne || home == CurrentHome.IdOrNone) return Results.LocalRedirect(Ours(to));
            var theirs = await accounts.OfAsync(http.User, ct);
            return theirs.FirstOrDefault(h => h.Id == home) is { } asked ? Asks(theirs, asked, to) : Results.NotFound();
        });
        homes.MapPost(Switch, async (HttpContext http, AccountHomes accounts, Homes here, KeptSignIns sessions, [FromForm] Guid? home, [FromForm] string? to, [FromForm] string? then, CancellationToken ct) =>
        {
            if (here.OnlyOne) return Results.NotFound();
            if ((await accounts.OfAsync(http.User, ct)).FirstOrDefault(h => h.Id == home) is not { } next) return Script(http) ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.LocalRedirect(Page);
            // Also when it's open already: another tab may have come back to it, and then there's nothing to do.
            if (next.Id != CurrentHome.IdOrNone && !await sessions.SwitchAsync(http, next.Id)) return Results.Challenge(authenticationSchemes: [CookieAuthenticationDefaults.AuthenticationScheme]);
            // What the browser itself kept of the other home's pictures and files, some of which have the same address in both.
            http.Response.Headers["Clear-Site-Data"] = "\"cache\"";
            if (Script(http)) return Results.NoContent();
            if (then is null || !ComeBack.IsOurs(then)) return Results.LocalRedirect(Ours(to));
            var form = await http.Request.ReadFormAsync(ct);
            // The token in it is for the home that's open now.
            using var _ = CurrentHome.Be(next.Id);
            await new RazorComponentResult<BackAgain>(new
            {
                Home = next, Action = then, Back = Ours(to),
                Typed = (IReadOnlyList<KeyValuePair<string, string>>)[.. form.Where(f => f.Key.StartsWith(Kept, StringComparison.Ordinal)).SelectMany(f => f.Value.Select(v => KeyValuePair.Create(f.Key[Kept.Length..], v ?? "")))],
            }).ExecuteAsync(http);
            return Results.Empty;
        });

        static RazorComponentResult Asks(IReadOnlyList<HomeOf> theirs, HomeOf? asked, string? to) => new RazorComponentResult<WhichHome>(new { Theirs = theirs, Open = CurrentHome.IdOrNone, Asked = asked, To = Ours(to) });
        static bool Script(HttpContext http) => http.Request.Headers.ContainsKey(BeforeReplaced.Live);
    }

    private static string Ours(string? to) => to is not null && ComeBack.IsOurs(to) ? to : "/";
}

/// <summary>Somebody whose place in the home that's open is over, or who isn't in it, chooses among their others. After their place is known, and before anything is refused for the lack of one.</summary>
internal sealed class NoPlaceHere(RequestDelegate next, Homes homes, ModuleSet modules)
{
    public Task InvokeAsync(HttpContext context)
    {
        var at = context.GetEndpoint()?.Metadata;
        return homes.OnlyOne || !modules.IsFront || CurrentHome.IdOrNone is null || context.User is not { Identity.IsAuthenticated: true } || context.User.IsMember()
            || AuthSetup.SchemeOf(context.Request) != CookieAuthenticationDefaults.AuthenticationScheme || at is null || at.GetMetadata<IAllowAnonymous>() is not null || at.GetMetadata<AnyHomeAttribute>() is not null
            ? next(context) : HomelessPages.ChooseAsync(context, false);
    }
}
