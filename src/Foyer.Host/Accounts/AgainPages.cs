using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Where a recovery code leads: a new way in on this device, and then new codes. Until then that session opens nothing else (<see cref="AccountPages.Before"/>).</summary>
internal static class AgainPages
{
    public const string Again = AccountPages.Account + "/again", Password = Again + "/password", Lost = AccountPages.Account + "/lost";

    private const string Token = "__RequestVerificationToken";

    public static void MapAgain(this RouteGroupBuilder all)
    {
        var pages = all.MapGroup("");
        // For nobody else: any other session would add a way in here without being asked who it is.
        pages.AddEndpointFilter(async (context, next) => context.HttpContext.Who().Session.Methods.Contains(AccountSessions.Recovered) ? await next(context) : Results.LocalRedirect(AccountPages.Account));

        pages.MapGet(Again, async (string? wrong, HttpContext http, Passkeys passkeys) =>
            StrictPages.Page<InAgain>(new { Device = DeviceKind.Of(http.Request), Options = await passkeys.AskToMakeAsync(http, http.Who().Account), Wrong = wrong is not null }));
        pages.MapPost(Again, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, CancellationToken ct) =>
            await AccountPages.AddPasskeyAsync(http, answer, ct) is { } id && await BeginAsync(http, Shown.ByPasskey(http.Who().Account, id), ct) ? Results.LocalRedirect(CodesPages.Codes) : Results.LocalRedirect(Again + "?wrong=1"));

        // Once there's a way in and new codes, and before anything else of Foyer, for everyone who signs in until it's said. They who typed the code have shown who they are. Anybody else has a passkey from before,
        // perhaps on the very phone that's lost, and is asked at each step.
        var after = all.MapGroup("");
        after.AddEndpointFilter(async (context, next) => context.HttpContext.Who().Account.RecoveredAt is not null ? await next(context) : Results.LocalRedirect(AccountPages.Account));
        after.MapGet(Lost, async (HttpContext http, AccountsDbContext db, IZones zones, TimeProvider clock, CancellationToken ct) => StrictPages.Page<WhatsLost>(new
        {
            Ways = await AccountPages.WaysAsync(db, zones, clock, http.Who().Account, ct), HasPassword = http.Who().Account.PasswordHash is not null, Asks = !IsBack(http),
        }));
        after.MapPost(Lost + "/remove", async ([FromForm(Name = Token)] string? _, [FromForm] string? id, [FromForm] string? sure, HttpContext http, AccountsDbContext db, CancellationToken ct) =>
        {
            var key = AccountPages.Read(id ?? "");
            if (key is null || await AccountPages.NameAsync(db, http, id!, ct) is not { } name) return Results.LocalRedirect(Lost);
            // Theirs, from the same list: asked the first time it's pressed, and looked at the second.
            if (!IsBack(http) && (sure is null || !await AccountPages.IsThemAsync(http, Act.RemoveWay, AccountPages.Removing(id!), ct)))
                return StrictPages.Page<BeforeSayingLost>(new { Action = Lost + "/remove", Id = id, What = AccountPages.Removing(id!), Way = name, By = await AccountPages.StillAsync(http, Act.RemoveWay, sure, ct) });
            await AccountPages.RemovePasskeyAsync(http, key, ct);
            return Results.LocalRedirect(Lost);
        });
        after.MapPost(Lost, async ([FromForm(Name = Token)] string? _, [FromForm] string? others, [FromForm] string? sure, HttpContext http, AccountSessions sessions, AccountsDbContext db, CancellationToken ct) =>
        {
            if (!IsBack(http) && (sure is null || !await AccountPages.IsThemAsync(http, Act.RemoveWay, Saying, ct)))
                return StrictPages.Page<BeforeSayingLost>(new { Action = Lost, What = Saying, By = await AccountPages.StillAsync(http, Act.RemoveWay, sure, ct) });
            var session = http.Who().Session;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await sessions.HoldAsync(session, ct) is not { RecoveredAt: not null } account) return Results.LocalRedirect(AccountPages.Account);
            // Not ticked, they stand again as they did. Only whoever typed the code may leave them so.
            if (others is not null || !IsBack(http)) await sessions.OthersOutAsync(http, account, session.Id, ct);
            await db.Accounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.RecoveredAt, (DateTimeOffset?)null), ct);
            await transaction.CommitAsync(ct);
            if (others is not null || !IsBack(http)) await sessions.SayAsync(account);
            else await sessions.StandAgainAsync(account, ct);
            return Results.LocalRedirect("/");
        });

        pages.MapPassword(Password, Again, async (http, ct) =>
        {
            var (session, account) = http.Who();
            return new(AccountPages.Whose(session), account.Username ?? await http.RequestServices.GetRequiredService<PaperCodes>().NameAsync(account.Id, ct), MayRename: false, MayBegin: true);
        }, async (http, chosen, numbers, ct) => await AccountPages.SavePasswordAsync(http, chosen, numbers, ct) && await BeginAsync(http, new Shown(http.Who().Account, ["pwd", "otp"], Password: chosen.Hash), ct) ? CodesPages.Codes : null);
    }

    /// <summary>What's asked before the others are signed out by somebody who didn't type the code.</summary>
    internal const string Saying = "lost";

    /// <summary>Whether this is the session that typed the code.</summary>
    private static bool IsBack(HttpContext http) => http.Who().Session.Methods.Contains(AccountSessions.CameBack);

    /// <summary>A whole session, in place of the one that could only do this.</summary>
    private static Task<bool> BeginAsync(HttpContext http, Shown shown, CancellationToken ct) => SignInPages.BeginAsync(http, shown.Finishing(http.Who().Account.RecoveredAt), ct);
}
