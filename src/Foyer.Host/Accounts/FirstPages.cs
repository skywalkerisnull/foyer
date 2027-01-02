using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Accounts;

/// <summary>A new Foyer's first pages: the server's code, a name, a passkey. Public on purpose, as nobody has an account yet. Once somebody has, each only leads to the sign-in page.</summary>
internal static class FirstPages
{
    public const string Code = "/welcome", Name = "/welcome/name", Passkey = "/welcome/passkey", Ask = "/welcome/passkey/ask", Password = "/welcome/password";

    private const string Token = "__RequestVerificationToken";

    private static string Whose(FirstPerson.Begun begun) => "first " + begun.Id.ToString("N");

    public static void MapFirst(this WebApplication app)
    {
        var pages = app.MapStrict(Ask);
        pages.AddEndpointFilter(async (context, next) =>
            await context.HttpContext.RequestServices.GetRequiredService<FirstPerson>().IsToComeAsync(context.HttpContext.RequestAborted) ? await next(context) : Results.LocalRedirect(SignInPages.SignIn));

        pages.MapGet(Code, (string? wrong, HttpContext http) => StrictPages.Page<FirstCode>(new { Device = DeviceKind.Of(http.Request), Wrong = wrong is not null })).AllowAnonymous();
        pages.MapPost(Code, async ([FromForm(Name = Token)] string? _, [FromForm] string? code, HttpContext http, FirstPerson first, CancellationToken ct) =>
            Results.LocalRedirect(await first.BeginAsync(http, code, ct) ? Name : Code + "?wrong=1")).AllowAnonymous();

        pages.MapGet(Name, (string? wrong, HttpContext http, FirstPerson first) => first.Of(http) is { } begun
            ? StrictPages.Page<FirstName>(new { Device = DeviceKind.Of(http.Request), begun.Name, Wrong = wrong is not null }) : Results.LocalRedirect(Code)).AllowAnonymous();
        pages.MapPost(Name, ([FromForm(Name = Token)] string? _, [FromForm] string? name, HttpContext http, FirstPerson first) =>
            Results.LocalRedirect(first.Of(http) is not { } begun ? Code : first.Name(http, begun, name) ? Passkey : Name + "?wrong=1")).AllowAnonymous();

        pages.MapGet(Passkey, (string? wrong, HttpContext http, FirstPerson first) => first.Of(http) is not { } begun ? Results.LocalRedirect(Code) : begun.Name.Length == 0 ? Results.LocalRedirect(Name)
            : StrictPages.Page<FirstPasskey>(new { Device = DeviceKind.Of(http.Request), Wrong = wrong is not null })).AllowAnonymous();
        pages.MapPost(Ask, async ([FromForm(Name = Token)] string? _, HttpContext http, FirstPerson first) =>
            first.Of(http) is { Name.Length: > 0 } begun ? Results.Content(await first.AskAsync(http, begun), "application/json") : Results.Conflict()).AllowAnonymous();
        pages.MapPost(Passkey, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, FirstPerson first, AccountSessions sessions, KnownDevices devices, CancellationToken ct) =>
        {
            if (first.Of(http) is not { Name.Length: > 0 } begun) return Results.LocalRedirect(Code);
            if (answer is not { Length: > 0 and < SignInPages.MostAnswer } || await first.MakeAsync(http, begun, answer, DeviceKind.Of(http.Request).Name, ct) is not { } account) return Results.LocalRedirect(Passkey + "?wrong=1");
            await SignInPages.BeginAsync(http, account, SignInPages.ByPasskey, sessions, devices, ct);
            return Results.LocalRedirect("/");
        }).AllowAnonymous();

        pages.MapPassword(Password, Passkey, (http, _) => Task.FromResult(http.RequestServices.GetRequiredService<FirstPerson>().Of(http) is { Name.Length: > 0 } begun
            ? new PasswordPages.Chooser(Whose(begun), Usernames.From(begun.Name, _ => false), MayRename: true, MayBegin: true) : null), async (http, chosen, numbers, ct) =>
        {
            var (first, services) = (http.RequestServices.GetRequiredService<FirstPerson>(), http.RequestServices);
            if (first.Of(http) is not { } begun || await first.MakeAsync(http, begun, chosen, numbers, ct) is not { } account) return null;
            await SignInPages.BeginAsync(http, account, SignInPages.ByPassword, services.GetRequiredService<AccountSessions>(), services.GetRequiredService<KnownDevices>(), ct);
            return "/";
        });
    }
}
