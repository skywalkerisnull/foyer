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

        // Once there's a way in and new codes, and before anything else of Foyer. For them who typed the code and nobody else: whoever has the lost phone isn't let in before this is done.
        var after = all.MapGroup("");
        after.AddEndpointFilter(async (context, next) => context.HttpContext.Who() is { Account.RecoveredAt: not null } who && who.Session.Methods.Contains(AccountSessions.CameBack) ? await next(context) : Results.LocalRedirect(AccountPages.Account));
        after.MapGet(Lost, async (string? wrong, HttpContext http, AccountsDbContext db, IZones zones, TimeProvider clock, CancellationToken ct) => StrictPages.Page<WhatsLost>(new
        {
            Ways = await AccountPages.WaysAsync(db, zones, clock, http.Who().Account, ct), HasPassword = http.Who().Account.PasswordHash is not null, Wrong = wrong is not null,
        }));
        // Nothing of a recovery counts before this. All of it at once: what's lost goes, and the old paper and password with it. Closed before, the account is as it was.
        after.MapPost(Lost, async ([FromForm(Name = Token)] string? _, [FromForm] string[]? gone, [FromForm] string? others, HttpContext http, AccountSessions sessions, Recovery recovery, Passkeys passkeys, AccountsDbContext db, CancellationToken ct) =>
        {
            var (session, ends) = (http.Who().Session, others is not null || gone is { Length: > 0 });
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await sessions.HoldAsync(session, ct) is not { RecoveredAt: not null } account) return Results.LocalRedirect(AccountPages.Account);
            foreach (var one in gone ?? [])
            {
                // One always stays. Nothing was done then, and they're asked again.
                if (AccountPages.Read(one) is not { } key || !await passkeys.RemoveAsync(account, key, ct)) return Results.LocalRedirect(Lost + "?wrong=1");
            }

            // Not ticked, and nothing removed: they stand again as they did.
            if (ends) await sessions.OthersOutAsync(http, account, session.Id, ct);
            else await sessions.DropCodesOfAsync(account.Id, ct);
            await recovery.FinishAsync(account, ct);
            await transaction.CommitAsync(ct);
            if (ends) await sessions.SayAsync(account);
            else await sessions.StandAgainAsync(account, ct);
            await sessions.FinishedAsync(http, CancellationToken.None);
            return Results.LocalRedirect("/");
        });

        pages.MapPassword(Password, Again, async (http, ct) =>
        {
            var (session, account) = http.Who();
            return new(AccountPages.Whose(session), account.Username ?? await http.RequestServices.GetRequiredService<PaperCodes>().NameAsync(account.Id, ct), MayRename: false, MayBegin: true);
        }, async (http, chosen, numbers, ct) => await AccountPages.SavePasswordAsync(http, chosen, numbers, ct) && await BeginAsync(http, new Shown(http.Who().Account, ["pwd", "otp"], Password: chosen.Hash), ct) ? CodesPages.Codes : null);
    }

    /// <summary>A whole session, in place of the one that could only do this.</summary>
    private static Task<bool> BeginAsync(HttpContext http, Shown shown, CancellationToken ct) => SignInPages.BeginAsync(http, shown.Finishing(http.Who().Account.RecoveredAt), ct);
}
