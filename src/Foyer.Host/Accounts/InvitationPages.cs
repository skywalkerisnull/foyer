using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Accounts;

/// <summary>Letting somebody back in (<see cref="LetBackIn"/>): the adult's side, on their account, and the side of whoever has the code, which is public on purpose and says nothing until the code is right.</summary>
internal static class InvitationPages
{
    public const string Invitation = "/sign-in/invitation", Passkey = Invitation + "/passkey", Ask = Passkey + "/ask", Password = Invitation + "/password", LetIn = AccountPages.Account + "/let-in";

    private const string Token = "__RequestVerificationToken";

    internal static string Letting(Guid person) => "let-in " + person.ToString("N");

    /// <summary>In the group of <see cref="AccountPages"/>.</summary>
    public static void MapLetIn(this RouteGroupBuilder pages)
    {
        pages.MapGet(LetIn + "/{person:guid}", async (Guid person, string? wrong, HttpContext http, LetBackIn letting, CancellationToken ct) =>
        {
            var (yes, why) = await letting.MayAsync(http.Who().Account, person, ct);
            return yes is { } may ? (IResult)StrictPages.Page<BeforeLettingIn>(new { Person = person, may.Who.Name, Waiting = await letting.WaitingAsync(person, ct), By = await AccountPages.StillAsync(http, Act.LetBackIn, wrong, ct) }) : StrictPages.Page<CantLetIn>(new { Why = why });
        });
        pages.MapPost(LetIn + "/{person:guid}", async (Guid person, [FromForm(Name = Token)] string? _, HttpContext http, LetBackIn letting, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!await AccountPages.IsThemAsync(http, Act.LetBackIn, Letting(person), ct)) return Results.LocalRedirect($"{LetIn}/{person}?wrong=1");
            var (yes, why) = await letting.MayAsync(http.Who().Account, person, ct);
            if (yes is not { } may) return StrictPages.Page<CantLetIn>(new { Why = why });
            return await letting.InviteAsync(http.Who().Session, may.Who, ct) is not { } code ? Results.LocalRedirect(AccountPages.Account)
                : StrictPages.Page<SendInvitation>(new { Person = person, may.Who.Name, At = new Uri(AccountsSetup.PublicAddress(configuration), Invitation).AbsoluteUri, Code = code });
        });
        // From the person's page, which is an ordinary one and can send nothing here.
        pages.MapGet(LetIn + "/{person:guid}/cancel", async (Guid person, HttpContext http, LetBackIn letting, CancellationToken ct) =>
        {
            var (yes, why) = await letting.MayAsync(http.Who().Account, person, ct, toCancel: true);
            return yes is { } may ? (IResult)StrictPages.Page<BeforeCancelling>(new { Person = person, may.Who.Name }) : StrictPages.Page<CantLetIn>(new { Why = why });
        });
        pages.MapPost(LetIn + "/{person:guid}/cancel", async (Guid person, [FromForm(Name = Token)] string? _, HttpContext http, LetBackIn letting, CancellationToken ct) =>
        {
            if ((await letting.MayAsync(http.Who().Account, person, ct, toCancel: true)).Yes is not null) await letting.CancelAsync(person, ct);
            return Results.LocalRedirect("/people/" + person);
        });
    }

    public static void MapInvitation(this WebApplication app)
    {
        var pages = app.MapStrict(Ask);
        pages.MapGet(Invitation, (string? wrong, HttpContext http) => StrictPages.Page<InvitationCode>(new { Device = DeviceKind.Of(http.Request), Wrong = wrong is not null })).AllowAnonymous();
        pages.MapPost(Invitation, async ([FromForm(Name = Token)] string? _, [FromForm] string? code, HttpContext http, LetBackIn letting, CancellationToken ct) =>
            Results.LocalRedirect(await letting.BeginAsync(http, code, ct) ? Passkey : Invitation + "?wrong=1")).AllowAnonymous();

        pages.MapGet(Passkey, (string? wrong, HttpContext http, LetBackIn letting) => letting.Of(http) is { } begun
            ? StrictPages.Page<ComeBackIn>(new { Device = DeviceKind.Of(http.Request), begun.Name, Wrong = wrong is not null }) : Results.LocalRedirect(Invitation)).AllowAnonymous();
        pages.MapPost(Ask, async ([FromForm(Name = Token)] string? _, HttpContext http, LetBackIn letting) =>
            letting.Of(http) is { } begun ? Results.Content(await letting.AskAsync(http, begun), "application/json") : Results.Conflict()).AllowAnonymous();
        pages.MapPost(Passkey, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, LetBackIn letting, CancellationToken ct) =>
        {
            if (letting.Of(http) is not { } begun) return Results.LocalRedirect(Invitation);
            if (answer is not { Length: > 0 and < SignInPages.MostAnswer } || await letting.MakeAsync(http, begun, answer, DeviceKind.Of(http.Request).Name, ct) is not { } shown) return Results.LocalRedirect(Passkey + "?wrong=1");
            await SignInPages.BeginAsync(http, shown, ct);
            return Results.LocalRedirect(CodesPages.Codes);
        }).AllowAnonymous();

        pages.MapPassword(Password, Passkey, async (http, ct) => http.RequestServices.GetRequiredService<LetBackIn>() is var letting && letting.Of(http) is { } begun
            ? new("let-in " + begun.Id.ToString("N"), await letting.UsernameAsync(begun, ct), MayRename: false, MayBegin: true) : null, async (http, chosen, numbers, ct) =>
        {
            var letting = http.RequestServices.GetRequiredService<LetBackIn>();
            if (letting.Of(http) is not { } begun || await letting.MakeAsync(http, begun, chosen, numbers, ct) is not { } shown) return null;
            await SignInPages.BeginAsync(http, shown, ct);
            return CodesPages.Codes;
        });
    }
}
