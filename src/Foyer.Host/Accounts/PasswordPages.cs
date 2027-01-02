using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Mvc;
using Net.Codecrete.QrCodeGenerator;

namespace Foyer.Host.Accounts;

/// <summary>
/// The pages where a password is chosen and an app added to go with it. They're the same wherever that's done: by the first person, on somebody's account, after a recovery code, and by one who's let back in.
/// </summary>
internal static class PasswordPages
{
    private const string Token = "__RequestVerificationToken";

    /// <summary>Who's choosing one.</summary>
    /// <param name="For">What the choice is kept for, and is good for nobody else.</param>
    /// <param name="Username">What goes with it until they've said another.</param>
    /// <param name="MayRename">Whether they may: only before there's an account.</param>
    /// <param name="MayBegin">Whether they may choose one just by coming here. Otherwise they've to have shown who they are first.</param>
    internal sealed record Chooser(string For, string Username, bool MayRename, bool MayBegin);

    /// <param name="pages">The group they're in, with its own rules about who may come.</param>
    /// <param name="at">Where they are.</param>
    /// <param name="instead">The page for a passkey.</param>
    /// <param name="who">Null when nobody may choose one here.</param>
    /// <param name="save">Saves it when the app's numbers are right, and says where they go then. Null when they weren't.</param>
    public static void MapPassword(this RouteGroupBuilder pages, string at, string instead, Func<HttpContext, CancellationToken, Task<Chooser?>> who, Func<HttpContext, NewPasswords.Chosen, string?, CancellationToken, Task<string?>> save)
    {
        async Task<NewPasswords.Chosen?> ChosenAsync(HttpContext http, NewPasswords passwords, CancellationToken ct) =>
            await who(http, ct) is { } one && passwords.Of(http, one.For) is { Hash.Length: > 0 } chosen ? chosen : null;

        IEndpointConventionBuilder[] all =
        [
            pages.MapGet(at, async (string? wrong, HttpContext http, NewPasswords passwords, CancellationToken ct) =>
            {
                if (await who(http, ct) is not { } one || (passwords.Of(http, one.For) ?? (one.MayBegin ? passwords.Begin(http, one.For, one.Username, NewPasswords.Lasts) : null)) is not { } chosen) return Results.LocalRedirect(instead);
                return StrictPages.Page<ChoosePassword>(new { At = at, Instead = instead, chosen.Username, one.MayRename, Wrong = Enum.TryParse<Refusal>(wrong, out var what) ? what : Refusal.None });
            }),
            pages.MapPost(at, async ([FromForm(Name = Token)] string? _, [FromForm] string? username, [FromForm] string? password, HttpContext http, NewPasswords passwords, CancellationToken ct) =>
            {
                if (await who(http, ct) is not { } one || passwords.Of(http, one.For) is not { } begun) return Results.LocalRedirect(at);
                var wrong = await passwords.ChooseAsync(http, begun, one.MayRename ? username : one.Username, password, ct);
                // A computer has no such app, so there it's the square at once.
                return Results.LocalRedirect(wrong != Refusal.None ? $"{at}?wrong={wrong}" : at + (DeviceKind.Of(http.Request).IsComputer ? "/square" : "/app"));
            }),
            pages.MapGet(at + "/app", async (HttpContext http, NewPasswords passwords, CancellationToken ct) =>
                await ChosenAsync(http, passwords, ct) is not { } chosen ? Results.LocalRedirect(at) : DeviceKind.Of(http.Request).IsComputer ? Results.LocalRedirect(at + "/square") : StrictPages.Page<NumbersApp>(new { At = at, Link = NewPasswords.Link(chosen) })),
            pages.MapGet(at + "/square", async (HttpContext http, NewPasswords passwords, CancellationToken ct) =>
                await ChosenAsync(http, passwords, ct) is { } chosen ? StrictPages.Page<AppSquare>(new { At = at, Square = Square.Of(NewPasswords.Link(chosen)), chosen.Secret }) : Results.LocalRedirect(at)),
            pages.MapGet(at + "/none", async (HttpContext http, NewPasswords passwords, CancellationToken ct) =>
                await ChosenAsync(http, passwords, ct) is not null ? StrictPages.Page<NoApp>(new { At = at }) : Results.LocalRedirect(at)),
            pages.MapGet(at + "/numbers", async (string? wrong, HttpContext http, NewPasswords passwords, CancellationToken ct) =>
                await ChosenAsync(http, passwords, ct) is not null ? StrictPages.Page<FirstNumbers>(new { At = at, Wrong = wrong is not null }) : Results.LocalRedirect(at)),
            pages.MapPost(at + "/numbers", async ([FromForm(Name = Token)] string? _, [FromForm] string? numbers, HttpContext http, NewPasswords passwords, CancellationToken ct) =>
            {
                if (await ChosenAsync(http, passwords, ct) is not { } chosen) return Results.LocalRedirect(at);
                if (await save(http, chosen, numbers, ct) is not { } then) return Results.LocalRedirect(at + "/numbers?wrong=1");
                NewPasswords.Forget(http);
                return Results.LocalRedirect(then);
            }),
        ];
        // The same as the pages around them: public only where those are.
        if (at.StartsWith(AccountPages.Account + "/", StringComparison.Ordinal)) return;
        foreach (var one in all) one.AllowAnonymous();
    }
}

/// <summary>A square code, as the path of an SVG: nothing to fetch, and nothing the strict policy would stop.</summary>
/// <param name="Side">How many dots wide it is, with the quiet edge a camera needs.</param>
/// <param name="Path">Its dark dots.</param>
public sealed record Square(int Side, string Path)
{
    private const int Edge = 4;

    public static Square Of(string text)
    {
        var code = QrCode.EncodeText(text, QrCode.Ecc.Medium);
        return new(code.Size + 2 * Edge, code.ToGraphicsPath(Edge));
    }
}
