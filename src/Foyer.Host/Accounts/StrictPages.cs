using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Foyer.Host.Accounts;

/// <summary>
/// The pages for signing in and for somebody's account. They're at the same address as all of Foyer, so a script that got into another page must find nothing here to use (docs/design/accounts.md, "Addresses"):
/// these have one script and two sheets, each named in their own content security policy, and nothing written into the page, no style attribute either. They're whole pages: put inside another they'd
/// have that one's policy.
/// </summary>
internal static class StrictPages
{
    public const string Script = Assets.StrictPath + "/js/accounts.js", ShellSheet = Assets.StrictPath + "/css/foyer.css", Sheet = Assets.StrictPath + "/css/accounts.css", Icons = Assets.StrictPath + "/icons/";

    /// <summary>What a page of these has on its request, for <see cref="Pipeline"/> to answer with in place of the usual.</summary>
    private const string Item = "foyer.accounts.policy";

    public static string? PolicyOf(HttpContext context) => context.Items[Item] as string;

    /// <param name="at">The address people open Foyer at. By name, where 'self' would take anything Foyer serves.</param>
    /// <param name="asks">What the script may ask for.</param>
    public static string Policy(Uri at, string asks)
    {
        var from = at.GetLeftPart(UriPartial.Authority);
        return $"default-src 'none'; script-src {from}{Script}; style-src {from}{ShellSheet} {from}{Sheet}; img-src {from}{Icons}; font-src {from}{Assets.StrictPath}/fonts/; connect-src {from}{asks}; "
            + "form-action 'self'; base-uri 'none'; frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types 'none'";
    }

    /// <summary>On every address of these. <see cref="UseStrictPages"/> goes by it, and so does what a form's token says (<see cref="StrictForms"/>).</summary>
    /// <param name="Policy">The content security policy of what's answered.</param>
    /// <param name="Asks">The one address that <see cref="Script"/> asks for itself, and that no browser opens as a page.</param>
    internal sealed record Strict(string Policy, string Asks);

    public static bool IsStrict(HttpContext context) => context.GetEndpoint()?.Metadata.GetMetadata<Strict>() is not null;

    public static RouteGroupBuilder MapStrict(this WebApplication app, string asks) => app.MapGroup("").WithMetadata(new Strict(Policy(AccountsSetup.PublicAddress(app.Configuration), asks), asks));

    /// <summary>
    /// These are only ever opened by somebody, as a page of their own. A script in another of Foyer's pages is at the same address, and would otherwise read them, codes and all, and send their forms. The browser
    /// says what it's asking for, and no script can have it say otherwise. Before anything is asked of anybody, and of the database.
    /// </summary>
    public static void UseStrictPages(this WebApplication app) => app.Use(async (http, next) =>
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<Strict>() is not { } strict)
        {
            await next(http);
            return;
        }

        var (request, response) = (http.Request, http.Response);
        if (request.Headers.ContainsKey("HX-Request"))
        {
            // Asked for by another page's script, to put inside it. The browser goes there instead.
            http.Items[Item] = strict.Policy;
            response.Headers["HX-Redirect"] = HttpMethods.IsGet(request.Method) ? request.Path + request.QueryString : "/";
            response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        var (what, how, from) = (request.Headers["Sec-Fetch-Dest"].ToString(), request.Headers["Sec-Fetch-Mode"].ToString(), request.Headers["Sec-Fetch-Site"].ToString());
        var mine = request.Path == strict.Asks ? what == "empty" && from == "same-origin" : what == "document" && how == "navigate" && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || from == "same-origin");
        if (mine)
        {
            http.Items[Item] = strict.Policy;
            await next(http);
            return;
        }

        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
        response.StatusCode = StatusCodes.Status403Forbidden;
        // Every browser since early 2023 says it. One that doesn't is told why, rather than let past.
        if (what.Length == 0) await RequestLimitsPipeline.SayAsync(http, "This browser is too old", "Signing in to Foyer needs a newer browser. Update this one, or open Foyer in another.", "", "Try again");
    });

    public static RazorComponentResult<T> Page<T>(object? with = null) where T : IComponent => with is null ? new() : new(with);
}

/// <summary>
/// A form's token is good for any form of Foyer's, so a script in an ordinary page has one. Here each says whether it was drawn on a strict page, and the strict pages take no other (<see cref="StrictPages"/>).
/// There only with Foyer's own accounts.
/// </summary>
internal sealed class StrictForms : IAntiforgeryAdditionalDataProvider
{
    private const string Word = "strict";

    public string GetAdditionalData(HttpContext context) => StrictPages.IsStrict(context) ? Word : "";
    public bool ValidateAdditionalData(HttpContext context, string additionalData) => !StrictPages.IsStrict(context) || additionalData == Word;
}
