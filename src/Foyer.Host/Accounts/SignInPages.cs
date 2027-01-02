using Foyer.Host.Auth;
using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Accounts;

/// <summary>Signing in with Foyer's own accounts (docs/design/accounts.md, "The pages"). Each address here is public on purpose: nobody is signed in yet.</summary>
internal static class SignInPages
{
    public const string SignIn = "/sign-in", Ask = "/sign-in/passkey", Other = "/sign-in/other", Forget = "/sign-in/forget";

    private const string Token = "__RequestVerificationToken";

    public static void MapSignIn(this WebApplication app)
    {
        var pages = app.MapStrict(Ask);
        pages.MapGet(SignIn, async (string? to, string? again, string? wrong, HttpContext http, AccountSessions sessions, KnownDevices devices, FirstPerson first, CancellationToken ct) =>
        {
            // Signed in already, in another window perhaps. Asked who they are again, they still have to say.
            if (again is null && await sessions.OfAsync(http, ct) is not null) return Results.LocalRedirect(Back(to));
            var known = await devices.OfAsync(http, ct);
            if (known is null && await first.IsToComeAsync(ct)) return Results.LocalRedirect(FirstPages.Code);
            return StrictPages.Page<SignInPage>(new { known?.Name, Device = DeviceKind.Of(http.Request), To = Back(to), Wrong = wrong is not null });
        }).AllowAnonymous();

        pages.MapGet(Other, (string? to, HttpContext http) => StrictPages.Page<OtherWays>(new { Device = DeviceKind.Of(http.Request), To = Back(to) })).AllowAnonymous();

        // What the browser is to ask its passkey. Asked for as they press, so that it's fresh however long the page has been open. It names nobody.
        pages.MapPost(Ask, async ([FromForm(Name = Token)] string? _, HttpContext http, Passkeys passkeys) => Results.Content(await passkeys.AskToSignInAsync(http), "application/json")).AllowAnonymous();

        pages.MapPost(SignIn, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, [FromForm] string? to, HttpContext http, Passkeys passkeys, AccountSessions sessions, KnownDevices devices, CancellationToken ct) =>
        {
            // The same words whatever was wrong with it.
            if (answer is not { Length: > 0 and < MostAnswer } || await passkeys.SignInAsync(http, answer, ct) is not { } account) return Results.LocalRedirect($"{SignIn}?wrong=1&to={Uri.EscapeDataString(Back(to))}");
            await BeginAsync(http, account, sessions, devices, ct);
            return Results.LocalRedirect(Back(to));
        }).AllowAnonymous();

        pages.MapPost(Forget, async ([FromForm(Name = Token)] string? _, [FromForm] string? to, HttpContext http, KnownDevices devices, CancellationToken ct) =>
        {
            await devices.ForgetAsync(http, ct);
            return Results.LocalRedirect($"{SignIn}?to={Uri.EscapeDataString(Back(to))}");
        }).AllowAnonymous();
    }

    /// <summary>More than any passkey's answer has.</summary>
    internal const int MostAnswer = 20_000;

    /// <summary>They've shown who they are, with a passkey: this browser is theirs, and nobody else's who was signed in to Foyer in it.</summary>
    internal static async Task BeginAsync(HttpContext http, Account account, AccountSessions sessions, KnownDevices devices, CancellationToken ct)
    {
        await sessions.BeginAsync(http, account, ["hwk", "user"], ct);
        await devices.RememberAsync(http, account, ct);
        if (http.User.FindFirst("sub")?.Value is { } before && before != account.Subject) await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    /// <summary>Where they were going: to have their sign-in finished, or to their account. Anything else said is somebody's who'd like to send them elsewhere, and is Home.</summary>
    internal static string Back(string? to) =>
        to is { Length: < 4000 } && ComeBack.IsOurs(to) && (to.StartsWith(ProviderSetup.Authorize + "?", StringComparison.Ordinal) || to == AccountPage || to.StartsWith(AccountPage + "/", StringComparison.Ordinal)) ? to : "/";

    public const string AccountPage = "/account";
}
