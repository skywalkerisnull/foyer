using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Components;

namespace Foyer.Host.Accounts;

/// <summary>
/// The pages for signing in and for somebody's account. They're at the same address as all of Foyer, so a script that got into another page must find nothing here to use (docs/design/accounts.md, "Addresses"):
/// these have one script and two sheets, each named in their own content security policy, and nothing written into the page, no style attribute either. They're whole pages: put inside another they'd
/// have that one's policy.
/// </summary>
internal static class StrictPages
{
    public const string Script = "/_foyer/js/accounts.js", ShellSheet = "/_foyer/css/foyer.css", Sheet = "/_foyer/css/accounts.css";

    /// <summary>What a page of these has on its request, for <see cref="Pipeline"/> to answer with in place of the usual.</summary>
    private const string Item = "foyer.accounts.policy";

    public static string? PolicyOf(HttpContext context) => context.Items[Item] as string;

    /// <param name="at">The address people open Foyer at. By name, where 'self' would take anything Foyer serves.</param>
    /// <param name="asks">What the script may ask for.</param>
    public static string Policy(Uri at, string asks)
    {
        var from = at.GetLeftPart(UriPartial.Authority);
        return $"default-src 'none'; script-src {from}{Script}; style-src {from}{ShellSheet} {from}{Sheet}; img-src {from}/_foyer/icons/; font-src {from}/_foyer/fonts/; connect-src {from}{asks}; "
            + "form-action 'self'; base-uri 'none'; frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types 'none'";
    }

    public static RouteGroupBuilder MapStrict(this WebApplication app, string asks)
    {
        var policy = Policy(AccountsSetup.PublicAddress(app.Configuration), asks);
        var group = app.MapGroup("");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Items[Item] = policy;
            if (!http.Request.Headers.ContainsKey("HX-Request")) return await next(context);
            // Asked for by another page's script, to put inside it. The browser goes there instead.
            http.Response.Headers["HX-Redirect"] = HttpMethods.IsGet(http.Request.Method) ? http.Request.Path + http.Request.QueryString : "/";
            return Results.NoContent();
        });
        return group;
    }

    public static RazorComponentResult<T> Page<T>(object? with = null) where T : IComponent => with is null ? new() : new(with);
}
