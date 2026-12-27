namespace Prospera.Server.Web;

/// <summary>
/// A page whose slow figures come after it. It is sent at once with grey shapes in their place (<c>Components/Waiting</c>), and js/pages.js
/// asks for the whole page and puts those parts in. Only for figures that aren't remembered, so a page that is quick has no shapes.
/// </summary>
internal static class Later
{
    /// <summary>Set by js/pages.js, so a browser that has it runs scripts. Without it a page is always whole.</summary>
    public const string CookieName = "prospera.script";

    /// <summary>
    /// Whether the figures may come later. Not after a form: its answer says what became of it, whole. A script that fetches a page asks
    /// for the "whole" one when it isn't to be looked at yet, or when it has to go to a place in it.
    /// </summary>
    public static bool MayBe(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && !request.IsHtmx() && request.HttpContext.RequestServices.GetRequiredService<PageState>().Refused is null
        && (request.IsFetchedPage() ? request.Headers["X-Prospera-Page"] != "whole" : request.Cookies.ContainsKey(CookieName));

    /// <summary>For a browser that has stopped running scripts: forgets that it did, and shows the page whole.</summary>
    public static string WholeUrl(HttpRequest request) => "/prospera/whole?page=" + Uri.EscapeDataString(request.Path + request.QueryString);

    public static void MapWhole(this IEndpointRouteBuilder app) => app.MapGet(ProsperaAddress.Within("/prospera/whole"), (HttpContext context, string? page) =>
    {
        context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = ProsperaAddress.Root });
        return Results.Redirect(LocalUrl.Safe(page));
    });
}
