using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components.Endpoints;

namespace Prospera.Server.Web;

/// <summary>On a form's endpoint: the <c>@page</c> address of the page the form is on.</summary>
internal sealed record FormPageMetadata(string Page);

/// <summary>Finds the page a request came from, to go back to it.</summary>
internal static partial class FormPage
{
    /// <summary>
    /// The page, as a path on this site. For a <c>MapForm</c> endpoint it is the form's page, with the query it had (filters),
    /// which <c>PostForm</c> puts in the form's address. For a page it is the page itself. Otherwise the browser says.
    /// </summary>
    public static string Of(HttpContext context)
    {
        var request = context.Request;
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<FormPageMetadata>() is { } form)
        {
            return LocalUrl.Safe(PathOf(form.Page, request.RouteValues) + request.QueryString);
        }

        if (endpoint?.Metadata.GetMetadata<ComponentTypeMetadata>() is not null || (HttpMethods.IsGet(request.Method) && !request.IsHtmx()))
        {
            return LocalUrl.Safe(request.Path + request.QueryString);
        }

        foreach (var header in (ReadOnlySpan<string>)["HX-Current-URL", "Referer"])
        {
            if (Uri.TryCreate(request.Headers[header], UriKind.Absolute, out var from) && from.Authority == request.Host.Value)
            {
                return LocalUrl.Safe(from.PathAndQuery);
            }
        }

        return ProsperaAddress.Home;
    }

    /// <summary>"/prospera/accounts/{id}" with the id in its place.</summary>
    public static string PathOf(string page, RouteValueDictionary values) =>
        Parameter().Replace(page, m => Uri.EscapeDataString(values[m.Groups[1].Value]?.ToString() ?? ""));

    /// <summary>The names of the parameters in a page's address.</summary>
    public static IEnumerable<string> ParametersOf(string page) => Parameter().Matches(page).Select(m => m.Groups[1].Value);

    /// <summary>Whether htmx asked for a piece of a page. The shell's own fetching of a whole page says that it is boosted as well.</summary>
    public static bool IsHtmx(this HttpRequest request) => request.Headers.ContainsKey("HX-Request") && !request.Headers.ContainsKey("HX-Boosted");

    /// <summary>
    /// A page that js/pages.js fetches to swap in, or only in case it is wanted next. It may never be looked at, so nothing that is
    /// said once may be said in it.
    /// </summary>
    public static bool IsFetchedPage(this HttpRequest request) => request.Headers.ContainsKey("X-Prospera-Page");

    /// <summary>A form sent from a panel over a page (js/panel.js), which stays: the answer is that panel again, or where to go next.</summary>
    public static bool IsFromPanel(this HttpRequest request) => request.Headers.ContainsKey("X-Prospera-Panel");

    /// <summary>Whether two addresses with parameters are the same, whatever each asks of a parameter: /a/{id} and /a/{id:guid}.</summary>
    public static bool IsSame(string? pattern, string? other) =>
        pattern is not null && other is not null && string.Equals(Parameter().Replace(pattern, "{$1}"), Parameter().Replace(other, "{$1}"), StringComparison.OrdinalIgnoreCase);

    /// <summary>Sends the browser to another page, whether it or htmx made the request.</summary>
    public static void GoTo(this HttpResponse response, string url)
    {
        if (response.HttpContext.Request.IsHtmx()) response.Headers["HX-Redirect"] = url;
        else response.Redirect(url);
    }

    [GeneratedRegex(@"\{(\w+)[^}]*\}")]
    private static partial Regex Parameter();
}
