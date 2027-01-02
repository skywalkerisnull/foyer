using System.Security.Cryptography;
using System.Text.Json;
using Foyer.Host.Accounts;
using Foyer.Host.Components.SigningIn;
using Foyer.Host.Home;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Auth;

/// <summary>
/// Sends somebody to show again who they are, and back to what they were doing (docs/design/accounts.md, "What asks again"). A page is opened again by itself. A form is kept, and shown to be pressed:
/// it's never sent by itself.
/// </summary>
internal static class AskingAgain
{
    public const string GoOn = "/go-on";

    /// <summary>On a challenge: it's this, and what it's for.</summary>
    public const string Item = "foyer.again";

    /// <summary>The same in the address the provider is asked at. A word from a fixed list, so nobody can write on that page.</summary>
    public const string About = "about";

    public static async Task AskAsync(HttpContext http, FreshFor what)
    {
        var (request, asked) = (http.Request, new FreshRequirement(what));
        var boosted = request.Headers.ContainsKey("HX-Request");
        // No page that somebody opened: an app, a script, or what a phone keeps.
        if (AuthSetup.IsApiRequest(request) || AuthSetup.IsHubRequest(request) || (!boosted && (ComeBack.IsFragment(request.Path) || request.Headers["Sec-Fetch-Mode"] is [{ Length: > 0 } and not "navigate"])))
        {
            Bare(http);
            http.Response.Headers.WWWAuthenticate = NotFresh.Says(asked);
            return;
        }

        var back = HttpMethods.IsPost(request.Method)
            ? await http.RequestServices.GetRequiredService<KeptForms>().KeepAsync(http, what) ? GoOn : ComeBack.AfterSignIn(http)
            // A file is no page to come back to: they press for it again where they were.
            : what == FreshFor.Copy ? Uri.TryCreate(request.Headers.Referer, UriKind.Absolute, out var from) && from.Authority == request.Host.Value && from.AbsolutePath != request.Path && ComeBack.IsOurs(from.PathAndQuery) ? from.PathAndQuery : "/"
            // A piece of a page by its own address has a page there, which asks.
            : boosted && !ComeBack.IsFragment(request.Path) && ComeBack.IsOurs(request.Path) ? request.PathBase + request.Path + request.QueryString
            : ComeBack.To(http);
        if (boosted)
        {
            // A piece of a page can't be sent elsewhere: the whole of it goes, and is asked there.
            Bare(http);
            http.Response.Headers["HX-Redirect"] = back;
            return;
        }

        if (back == GoOn) http.Response.Redirect(GoOn);
        else await ChallengeAsync(http, what, back);
    }

    public static Task ChallengeAsync(HttpContext http, FreshFor what, string back) =>
        http.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties(new Dictionary<string, string?> { [Item] = what.ToString() }) { RedirectUri = back });

    private static void Bare(HttpContext http)
    {
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages) pages.Enabled = false;
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
    }

    /// <summary>Where a form that was kept is shown, to be pressed. One of the strict pages, as what was typed is on it. Only with Foyer's own accounts.</summary>
    public static void MapGoOn(this WebApplication app) => app.MapStrict(GoOn + "/none").MapGet(GoOn, async (HttpContext http, KeptForms forms, Freshness freshness) =>
    {
        if (forms.Of(http) is not { } kept) return Results.LocalRedirect("/");
        if (!freshness.Is(http, new(kept.For)))
        {
            await ChallengeAsync(http, kept.For, GoOn);
            return Results.Empty;
        }

        KeptForms.Forget(http);
        return StrictPages.Page<GoOnPage>(new { kept.To, kept.From, About = Words(kept.For), kept.Fields });
    }).RequireAuthorization(Policies.Member);

    /// <summary>"You're about to ...". Null for what isn't one of them.</summary>
    public static string? Words(string? about) => Enum.TryParse<FreshFor>(about, out var what) && Enum.IsDefined(what) ? Words(what) : null;

    public static string Words(FreshFor what) => what switch
    {
        FreshFor.Money => "open Prospera",
        FreshFor.Running => "open the pages that run Foyer",
        FreshFor.Bank => "connect a bank",
        FreshFor.Calendar => "connect a calendar",
        FreshFor.LettingIn => "change who may open a part of Foyer",
        FreshFor.Adults => "change who's an adult here",
        FreshFor.WhoIsWho => "say whose sign-in this is",
        FreshFor.Assistant => "let an assistant do more",
        FreshFor.Copy => "take a copy of what's in Prospera",
        _ => throw new ArgumentOutOfRangeException(nameof(what)),
    };
}

/// <summary>A form somebody pressed just before they were asked who they are, kept in their own browser and closed with Foyer's keys.</summary>
internal sealed class KeptForms(IDataProtectionProvider keys, IAntiforgery antiforgery, TimeProvider clock)
{
    /// <summary>A browser keeps 4,096 characters of a cookie, its name and all, and closing it makes it longer by half.</summary>
    private const int Most = 2500;
    private const string Name = "form", Token = "__RequestVerificationToken";
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(15);

    /// <param name="To">Where it goes.</param>
    /// <param name="From">The page it was on.</param>
    /// <param name="Who">Whose it is. Somebody else who signs in meanwhile isn't shown it.</param>
    /// <param name="Home">And the home it's for.</param>
    /// <param name="For">What they were asked for.</param>
    /// <param name="Fields">What they typed.</param>
    internal sealed record Kept(string To, string From, string Who, Guid Home, FreshFor For, IReadOnlyList<KeyValuePair<string, string>> Fields);

    /// <summary>False when it can't be: it has a file or too much in it, or isn't a form of ours. Then it's as lost as with a sign-in that ended, and the page says so.</summary>
    public async Task<bool> KeepAsync(HttpContext http, FreshFor what)
    {
        var request = http.Request;
        if (!request.HasFormContentType || request.ContentLength is not (> 0 and < 4 * Most) || http.User.FindFirst("sub")?.Value is not { } who || !await antiforgery.IsRequestValidAsync(http)) return false;
        var form = await request.ReadFormAsync(http.RequestAborted);
        if (form.Files.Count > 0) return false;
        var fields = form.Where(f => f.Key != Token).SelectMany(f => f.Value, (f, v) => KeyValuePair.Create(f.Key, v ?? "")).ToList();
        var kept = JsonSerializer.Serialize(new Kept(request.PathBase + request.Path + request.QueryString, ComeBack.To(http), who, CurrentHome.Id, what, fields));
        if (kept.Length > Most) return false;
        http.Response.Cookies.Append(ClosedCookies.Name(Name), Protector.Protect(kept, clock.GetUtcNow() + Lasts), Options(Lasts));
        return true;
    }

    public Kept? Of(HttpContext http)
    {
        if (http.Request.Cookies[ClosedCookies.Name(Name)] is not { Length: > 0 } closed) return null;
        try
        {
            var kept = JsonSerializer.Deserialize<Kept>(Protector.Unprotect(closed, out var until));
            return until > clock.GetUtcNow() && kept?.Who == http.User.FindFirst("sub")?.Value && kept?.Home == CurrentHome.Id ? kept : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null;
        }
    }

    public static void Forget(HttpContext http) => http.Response.Cookies.Delete(ClosedCookies.Name(Name), Options(null));

    private ITimeLimitedDataProtector Protector => keys.CreateProtector("foyer.kept-form.v1").ToTimeLimitedDataProtector();

    private static CookieOptions Options(TimeSpan? lasts) => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = lasts, IsEssential = true };
}
