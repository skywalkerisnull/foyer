using System.Globalization;
using Feeding.Contracts.V1;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Feeding.Module.Web;

/// <summary>
/// Which child this request is about, for every call its <see cref="FeedingClient"/> makes. A page shows the one its address says (<c>?baby=</c>), or the
/// one last looked at (a cookie), or the first; one who's been put away only when its address says so. A form is for the child it carries and no other: without one nothing is sent, and the API refuses when there
/// are several. So does an assistant's call, or anything else that's no page.
/// </summary>
public sealed class CurrentBaby(IHttpContextAccessor accessor)
{
    public const string Field = "baby", Cookie = "feeding_baby";

    private Task<IReadOnlyList<Baby>>? babies;
    private Task<int?>? found;
    // Not a field: a page's other parts are asking meanwhile, and are about its own child.
    private readonly AsyncLocal<int?> only = new();

    /// <summary>Known once anything has been asked of the API.</summary>
    public int? Known => only.Value ?? (found is { IsCompletedSuccessfully: true } id ? id.Result : null);

    /// <summary>The same, when there are several to tell apart, or nobody has asked how many.</summary>
    public int? OneOfSeveral => babies is { IsCompletedSuccessfully: true, Result.Count: 1 } ? null : Known;

    /// <summary>For what goes child by child: until it's disposed, every call is about this one.</summary>
    public IDisposable Only(int baby)
    {
        var before = only.Value;
        only.Value = baby;
        return new Then(() => only.Value = before);
    }

    internal Task<IReadOnlyList<Baby>> AllAsync(Func<Task<IReadOnlyList<Baby>>> list) => babies ??= list();

    internal async Task<int?> IdAsync(Func<Task<IReadOnlyList<Baby>>> list) => only.Value ?? await (found ??= FindAsync(list));

    private async Task<int?> FindAsync(Func<Task<IReadOnlyList<Baby>>> list)
    {
        if (accessor.HttpContext is not { } http || http.Features.Get<IHttpRequestFeature>() is not { } sent) return null;
        // What's round the page is drawn beside it, by another thread, and a request's Query, Cookies and Form aren't for two: the first to look keeps what it found
        // while the other is looking. So this goes by what was sent, which nothing changes.
        if (IsForm(sent.Headers.ContentType.ToString()))
        {
            // A page's has been read by the time it's drawn.
            var form = Number((http.Features.Get<IFormFeature>()?.Form ?? await http.Request.ReadFormAsync(http.RequestAborted))[Field]);
            // Not one a phone kept and sends later: that's nobody choosing, and they may have gone on to another child since.
            if (form is { } theirs && !sent.Headers.ContainsKey("X-Foyer-Change")) Remember(http, sent, theirs);
            return form;
        }

        if (!HttpMethods.IsGet(sent.Method)) return null;
        var all = await AllAsync(list);
        if (Number(QueryHelpers.ParseQuery(sent.QueryString).GetValueOrDefault(Field)) is { } asked)
        {
            // Not by a page that only keeps itself up to date, nor by the worker keeping each child's pages: a script takes anything ("*/*"), and a browser going to a page asks for HTML.
            // A page the shell swaps in is asked for by a script too, maybe ahead of any tap: children.js says so once it's there.
            if (all.Any(b => b.Id == asked && !b.PutAway) && !sent.Headers.ContainsKey("X-Foyer-Live") && sent.Headers.Accept != "*/*") Remember(http, sent, asked);
            return asked;
        }

        return Number(Last(sent)) is { } last && all.Any(b => b.Id == last && !b.PutAway) ? last : all.FirstOrDefault(b => !b.PutAway)?.Id;
    }

    private static bool IsForm(string type) => type.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) || type.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase);

    private static string? Last(IHttpRequestFeature sent) => CookieHeaderValue.TryParseList(sent.Headers.Cookie, out var cookies) ? cookies.FirstOrDefault(c => c.Name == Cookie)?.Value.ToString() : null;

    private static int? Number(string? said) => int.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    /// <summary>By the page alone. What the shell draws round it has one of these of its own and runs beside it, and two can't write a response's headers at once.</summary>
    private void Remember(HttpContext http, IHttpRequestFeature sent, int baby)
    {
        if (!ReferenceEquals(http.Features.Get<IServiceProvidersFeature>()?.RequestServices.GetService(typeof(CurrentBaby)), this)) return;
        var text = baby.ToString(CultureInfo.InvariantCulture);
        if (Last(sent) == text || http.Response.HasStarted) return;
        // Not HttpOnly: children.js writes it too.
        http.Response.Cookies.Append(Cookie, text, new() { Secure = http.Request.IsHttps, SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax, IsEssential = true, MaxAge = TimeSpan.FromDays(400), Path = "/" });
    }

    private sealed class Then(Action act) : IDisposable
    {
        public void Dispose() => act();
    }
}
