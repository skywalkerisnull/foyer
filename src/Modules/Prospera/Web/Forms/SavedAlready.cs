using Microsoft.AspNetCore.WebUtilities;

namespace Prospera.Server.Web;

/// <summary>
/// What is said when a form is answered again (<see cref="SentForms"/>), so that someone who meant to add a second one just like it knows it
/// wasn't added. A panel says it itself. Any other page is told by a cookie, which it reads once: in its address it would go on into the page's next form.
/// </summary>
internal static class SavedAlready
{
    public const string Words = "This was saved already";

    private const string CookieName = "prospera.saved-already";

    // What a page says was done, by its address. Not what offers something to do next.
    private static readonly string[] Said = ["done", "saved", "linked", "ran", "finished"];

    /// <summary>The address without what it would say was done.</summary>
    public static string Without(string url)
    {
        var hash = url.IndexOf('#', StringComparison.Ordinal) is >= 0 and var h ? h : url.Length;
        var query = url.IndexOf('?', StringComparison.Ordinal) is >= 0 and var q && q < hash ? q : hash;
        var kept = QueryHelpers.ParseQuery(url[query..hash]).Where(p => !Said.Contains(p.Key)).SelectMany(p => p.Value, (p, v) => KeyValuePair.Create(p.Key, v));
        return QueryHelpers.AddQueryString(url[..query], kept) + url[hash..];
    }

    public static void TellNextPage(HttpContext context) => context.Response.Cookies.Append(CookieName, "1", Options(context, TimeSpan.FromMinutes(1)));

    /// <summary>Whether this page is to say so. It is said once, and not in a page that may never be looked at.</summary>
    public static bool IsToldTo(HttpContext context)
    {
        if (!context.Request.Cookies.ContainsKey(CookieName) || context.Request.IsFetchedPage() || context.Request.IsFromPanel()) return false;
        if (!context.Response.HasStarted) context.Response.Cookies.Delete(CookieName, Options(context, null));
        return true;
    }

    private static CookieOptions Options(HttpContext context, TimeSpan? age) =>
        new() { MaxAge = age, Path = ProsperaAddress.Root, HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, IsEssential = true };
}
