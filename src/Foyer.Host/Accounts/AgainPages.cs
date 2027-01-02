using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Where a recovery code leads: a new way in on this device, and then new codes. Until then that session opens nothing else (<see cref="AccountPages.Before"/>).</summary>
internal static class AgainPages
{
    public const string Again = AccountPages.Account + "/again", Password = Again + "/password";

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
