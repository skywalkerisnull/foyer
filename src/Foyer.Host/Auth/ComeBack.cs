namespace Foyer.Host.Auth;

/// <summary>The page someone was on, for after signing in or saving. Always one of ours: never another site's address, a fragment's or a form's.</summary>
internal static class ComeBack
{
    public static string To(HttpContext context)
    {
        var request = context.Request;
        var isPage = HttpMethods.IsGet(request.Method) && !IsFragment(request.Path) && (!request.Headers.ContainsKey("HX-Request") || request.Headers.ContainsKey("HX-Boosted"));
        if (isPage) return Ours(request.PathBase + request.Path + request.QueryString);
        return FromPage(request.Headers["HX-Current-URL"]) ?? FromPage(request.Headers.Referer) ?? "/";

        string? FromPage(string? said) => Uri.TryCreate(said, UriKind.Absolute, out var from) && from.Authority == request.Host.Value ? Ours(from.PathAndQuery) : null;
    }

    /// <summary>In the address come back to when a form was sent after the session had ended: the page then says it wasn't saved.</summary>
    public const string Unsaved = "unsaved";

    /// <summary>The same, saying so when what they sent is lost. A change sent from a phone's queue isn't: it waits there.</summary>
    public static string AfterSignIn(HttpContext context)
    {
        var back = To(context);
        var lost = HttpMethods.IsPost(context.Request.Method) && !context.Request.Headers.ContainsKey(Infrastructure.SentChanges.Header)
            && context.Request.Path.Value is not ("/signout" or "/theme" or "/search");
        return lost ? Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(back, Unsaved, "1") : back;
    }

    /// <summary>A browser reads "//elsewhere" and "/\\elsewhere" as another site.</summary>
    public static bool IsOurs(string path) => path.StartsWith('/') && (path.Length == 1 || path[1] is not ('/' or '\\'));

    /// <summary>A piece of a page, asked for by one: a card, or the number on the bell.</summary>
    public static bool IsFragment(PathString path) => path.Value is { } p && (p.Contains("/_parts/", StringComparison.OrdinalIgnoreCase) || p.Equals("/attention/count", StringComparison.OrdinalIgnoreCase));

    /// <summary>A piece of a page asked for by a script, wherever it is: a page in its place would be put inside the one it's for.</summary>
    public static bool WantsNoPage(HttpRequest request) => IsFragment(request.Path) || (request.Headers.ContainsKey("HX-Request") && !request.Headers.ContainsKey("HX-Boosted"));

    private static string Ours(string path) => IsOurs(path) ? path : "/";
}
