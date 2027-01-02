using System.Globalization;
using Foyer.Host.Auth;
using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Accounts;

/// <summary>Signing in with Foyer's own accounts (docs/design/accounts.md, "The pages"). Each address here is public on purpose: nobody is signed in yet.</summary>
internal static class SignInPages
{
    public const string SignIn = "/sign-in", Ask = "/sign-in/passkey", Other = "/sign-in/other", Forget = "/sign-in/forget",
        Password = "/sign-in/password", Numbers = "/sign-in/numbers", Code = "/sign-in/code", Lost = "/sign-in/lost", AskAtHome = "/sign-in/at-home", Nothing = "/sign-in/nothing";

    private const string Token = "__RequestVerificationToken";

    public static void MapSignIn(this WebApplication app)
    {
        var pages = app.MapStrict(Ask);
        MapByName(pages, app.Services.GetRequiredService<LetBackIn.Offer>().Yes);
        pages.MapGet(SignIn, async (string? to, string? again, string? wrong, HttpContext http, AccountSessions sessions, KnownDevices devices, FirstPerson first, CancellationToken ct) =>
        {
            // Signed in already, in another window perhaps. One let in by a recovery code may have found a passkey after all. Asked who they are again, they still have to say.
            if (again is null && await sessions.OfAsync(http, ct) is { } who && !who.Session.Methods.Contains(AccountSessions.Recovered)) return Results.LocalRedirect(Back(to));
            var known = await devices.OfAsync(http, ct);
            if (known is null && await first.IsToComeAsync(ct)) return Results.LocalRedirect(FirstPages.Code);
            return StrictPages.Page<SignInPage>(new { known?.Name, Device = DeviceKind.Of(http.Request), To = Back(to), Wrong = wrong is not null });
        }).AllowAnonymous();

        pages.MapGet(Other, (string? to, HttpContext http) => StrictPages.Page<OtherWays>(new { Device = DeviceKind.Of(http.Request), To = Back(to) })).AllowAnonymous();

        // What the browser is to ask its passkey. Asked for as they press, so that it's fresh however long the page has been open. It names nobody.
        pages.MapPost(Ask, async ([FromForm(Name = Token)] string? _, HttpContext http, Passkeys passkeys) => Results.Content(await passkeys.AskToSignInAsync(http), "application/json")).AllowAnonymous();

        pages.MapPost(SignIn, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, [FromForm] string? to, HttpContext http, Passkeys passkeys, CancellationToken ct) =>
        {
            // The same words whatever was wrong with it, but for one thing: they've shown that it's theirs.
            if (answer is not { Length: > 0 and < MostAnswer } || await passkeys.SignInAsync(http, answer, ct) is not { } shown || !await BeginAsync(http, shown, ct))
                return AccountSessions.Held(http) is { } lasts ? Wait(http, new(Waits.BeingRecovered, lasts, 0, false), Back(to)) : Results.LocalRedirect($"{SignIn}?wrong=1&to={Uri.EscapeDataString(Back(to))}");
            return Results.LocalRedirect(Back(to));
        }).AllowAnonymous();

        pages.MapPost(Forget, async ([FromForm(Name = Token)] string? _, [FromForm] string? to, HttpContext http, KnownDevices devices, CancellationToken ct) =>
        {
            await devices.ForgetAsync(http, ct);
            return Results.LocalRedirect($"{SignIn}?to={Uri.EscapeDataString(Back(to))}");
        }).AllowAnonymous();
    }

    internal static IResult Wait(HttpContext http, Waiting wait, string to)
    {
        http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.Lasts.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return new RazorComponentResult<WaitFirst>(new { Device = DeviceKind.Of(http.Request), Waiting = wait, To = to }) { StatusCode = StatusCodes.Status429TooManyRequests };
    }

    /// <summary>The ways that take a username (<see cref="ByName"/>), and where to go without any.</summary>
    private static void MapByName(RouteGroupBuilder pages, bool letsIn)
    {
        pages.MapGet(Password, (string? to, string? wrong, HttpContext http) => StrictPages.Page<PasswordSignIn>(new { Device = DeviceKind.Of(http.Request), To = Back(to), Wrong = wrong is not null })).AllowAnonymous();
        pages.MapPost(Password, async ([FromForm(Name = Token)] string? _, [FromForm] string? username, [FromForm] string? password, [FromForm] string? to, HttpContext http, ByName names, CancellationToken ct) =>
        {
            var found = await names.PasswordAsync(http, username, password, ct);
            return found.Wait is { } wait ? Wait(http, wait, Back(to)) : Results.LocalRedirect(With(found.Who is null ? Password + "?wrong=1" : Numbers, to));
        }).AllowAnonymous();

        pages.MapGet(Numbers, (string? to, string? wrong, HttpContext http, ByName names) => names.HalfOf(http) is null ? Results.LocalRedirect(With(Password, to))
            : StrictPages.Page<NumbersSignIn>(new { Device = DeviceKind.Of(http.Request), To = Back(to), Wrong = wrong is not null })).AllowAnonymous();
        pages.MapPost(Numbers, async ([FromForm(Name = Token)] string? _, [FromForm] string? numbers, [FromForm] string? to, HttpContext http, ByName names, CancellationToken ct) =>
        {
            if (names.HalfOf(http) is not { } half) return Results.LocalRedirect(With(Password, to));
            var found = await names.NumbersAsync(http, half, numbers, ct);
            if (found.Wait is { } wait) return Wait(http, wait, Back(to));
            if (found.Who is not { } shown || !await BeginAsync(http, shown, ct)) return AccountSessions.Held(http) is { } lasts ? Wait(http, new(Waits.BeingRecovered, lasts, 0, false), Back(to)) : Results.LocalRedirect(With(Numbers + "?wrong=1", to));
            return Results.LocalRedirect(Back(to));
        }).AllowAnonymous();

        pages.MapGet(Code, (string? wrong, HttpContext http) => StrictPages.Page<CodeSignIn>(new { Device = DeviceKind.Of(http.Request), Wrong = wrong is not null })).AllowAnonymous();
        pages.MapPost(Code, async ([FromForm(Name = Token)] string? _, [FromForm] string? username, [FromForm] string? code, HttpContext http, ByName names, CancellationToken ct) =>
        {
            var found = await names.RecoverAsync(http, username, code, ct);
            return found.Wait is { } wait ? Wait(http, wait, "/") : Results.LocalRedirect(found.Who is null ? Code + "?wrong=1" : AgainPages.Again);
        }).AllowAnonymous();

        pages.MapGet(Lost, (HttpContext http) => StrictPages.Page<LostPage>(new { Device = DeviceKind.Of(http.Request), LetsIn = letsIn })).AllowAnonymous();
        if (letsIn) pages.MapGet(AskAtHome, (HttpContext http) => StrictPages.Page<Components.SigningIn.AskAtHome>(new { Device = DeviceKind.Of(http.Request) })).AllowAnonymous();
        pages.MapGet(Nothing, (HttpContext http) => StrictPages.Page<NothingLeft>(new { Device = DeviceKind.Of(http.Request), LetsIn = letsIn })).AllowAnonymous();
    }

    /// <summary>A page of these, and where they're going after it.</summary>
    internal static string With(string page, string? to) => $"{page}{(page.Contains('?', StringComparison.Ordinal) ? '&' : '?')}to={Uri.EscapeDataString(Back(to))}";

    /// <summary>More than any passkey's answer has.</summary>
    internal const int MostAnswer = 20_000;

    /// <summary>They've shown who they are, by the whole of a method: this browser is theirs, and nobody else's who was signed in to Foyer in it. False when that way is gone by now.</summary>
    internal static async Task<bool> BeginAsync(HttpContext http, Shown shown, CancellationToken ct)
    {
        if (!await http.RequestServices.GetRequiredService<AccountSessions>().BeginAsync(http, shown, ct)) return false;
        if (http.User.FindFirst("sub")?.Value is { } before && before != shown.Account.Subject) await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return true;
    }

    /// <summary>Where they were going: to have their sign-in finished, or to their account. Anything else said is somebody's who'd like to send them elsewhere, and is Home.</summary>
    internal static string Back(string? to) =>
        to is { Length: < 4000 } && ComeBack.IsOurs(to) && (to.StartsWith(ProviderSetup.Authorize + "?", StringComparison.Ordinal) || to == AccountPage || to.StartsWith(AccountPage + "/", StringComparison.Ordinal)) ? to : "/";

    public const string AccountPage = "/account";
}
