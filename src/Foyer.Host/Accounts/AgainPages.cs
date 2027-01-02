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
        pages.MapPost(Again, async ([FromForm(Name = Token)] string? _, [FromForm] string? answer, HttpContext http, Passkeys passkeys, AccountManager accounts, AccountsDbContext db, CancellationToken ct) =>
        {
            if (answer is not { Length: > 0 and < SignInPages.MostAnswer } || await accounts.FindByIdAsync(http.Who().Account.Id.ToString()) is not { } account) return Results.LocalRedirect(Again + "?wrong=1");
            var names = await db.Passkeys.Where(p => p.AccountId == account.Id && p.Name != null).Select(p => p.Name!).ToListAsync(ct);
            if (!await passkeys.AddAsync(http, account, answer, AccountPages.NewName(answer, DeviceKind.Of(http.Request), names), ct)) return Results.LocalRedirect(Again + "?wrong=1");
            await BeginAsync(http, account, SignInPages.ByPasskey, ct);
            return Results.LocalRedirect(CodesPages.Codes);
        });

        // Once they have a way in and new codes, and before anything else of Foyer. Only a session made since the code comes here, and it can go nowhere else yet: so it isn't asked again who it is.
        var after = all.MapGroup("");
        after.AddEndpointFilter(async (context, next) => context.HttpContext.Who().Account.RecoveredAt is not null ? await next(context) : Results.LocalRedirect(AccountPages.Account));
        after.MapGet(Lost, async (HttpContext http, AccountsDbContext db, IZones zones, TimeProvider clock, CancellationToken ct) =>
            StrictPages.Page<WhatsLost>(new { Ways = await AccountPages.WaysAsync(db, zones, clock, http.Who().Account, ct), HasPassword = http.Who().Account.PasswordHash is not null }));
        after.MapPost(Lost + "/remove", async ([FromForm(Name = Token)] string? _, [FromForm] string? id, HttpContext http, Passkeys passkeys, AccountSessions sessions, AccountsDbContext db, CancellationToken ct) =>
        {
            if (AccountPages.Read(id ?? "") is { } which)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                if (await passkeys.RemoveAsync(http.Who().Account, which, ct))
                {
                    // As when one is removed on /account: whoever has that phone is out, whatever is ticked below.
                    await sessions.EndOthersAsync(http.Who().Account, http.Who().Session.Id, ct);
                    await transaction.CommitAsync(ct);
                    await sessions.SayAsync(http.Who().Account, ct);
                }
            }

            return Results.LocalRedirect(Lost);
        });
        after.MapPost(Lost, async ([FromForm(Name = Token)] string? _, [FromForm] string? others, HttpContext http, AccountSessions sessions, AccountsDbContext db, CancellationToken ct) =>
        {
            var (session, account) = http.Who();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Not ticked, they stand again as they did.
            if (others is not null) await sessions.EndOthersAsync(account, session.Id, ct);
            await db.Accounts.Where(a => a.Id == account.Id && a.RecoveredAt == account.RecoveredAt).ExecuteUpdateAsync(a => a.SetProperty(x => x.RecoveredAt, (DateTimeOffset?)null), ct);
            await transaction.CommitAsync(ct);
            if (others is not null) await sessions.SayAsync(account, ct);
            else await sessions.StandAgainAsync(account, ct);
            return Results.LocalRedirect("/");
        });

        pages.MapPassword(Password, Again, async (http, ct) =>
        {
            var (session, account) = http.Who();
            return new(AccountPages.Whose(session), account.Username ?? await http.RequestServices.GetRequiredService<PaperCodes>().NameAsync(account.Id, ct), MayRename: false, MayBegin: true);
        }, async (http, chosen, numbers, ct) =>
        {
            var services = http.RequestServices;
            await using (var transaction = await services.GetRequiredService<AccountsDbContext>().Database.BeginTransactionAsync(ct))
            {
                if (await services.GetRequiredService<AccountManager>().FindByIdAsync(http.Who().Account.Id.ToString()) is not { } account || !await services.GetRequiredService<NewPasswords>().SaveAsync(account, chosen, numbers, ct)) return null;
                await transaction.CommitAsync(ct);
            }

            await BeginAsync(http, http.Who().Account, SignInPages.ByPassword, ct);
            return CodesPages.Codes;
        });
    }

    /// <summary>A whole session, in place of the one that could only do this.</summary>
    private static Task BeginAsync(HttpContext http, Account account, string[] methods, CancellationToken ct) =>
        SignInPages.BeginAsync(http, account, methods, http.RequestServices.GetRequiredService<AccountSessions>(), http.RequestServices.GetRequiredService<KnownDevices>(), ct);
}
