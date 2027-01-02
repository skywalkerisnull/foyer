using Foyer.Host.Components.SigningIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Somebody's recovery codes: shown, and one typed back. In the group of <see cref="AccountPages"/>, so each asks for the account's session.</summary>
internal static class CodesPages
{
    public const string Codes = AccountPages.Account + "/codes", New = Codes + "/new", Check = Codes + "/check";

    private const string Token = "__RequestVerificationToken";

    /// <summary>What's being done, for the passkey to be asked about.</summary>
    internal const string Making = "codes";

    public static void MapCodes(this RouteGroupBuilder pages)
    {
        pages.MapGet(New, async (string? wrong, HttpContext http, CancellationToken ct) => http.Who().Account.NeedsCodes ? Results.LocalRedirect(Codes)
            : StrictPages.Page<BeforeNewCodes>(new { By = await AccountPages.StillAsync(http, Act.NewRecoveryCodes, wrong, ct) }));
        pages.MapPost(New, async ([FromForm(Name = Token)] string? _, HttpContext http, PaperCodes paper, CancellationToken ct) =>
        {
            if (!await AccountPages.IsThemAsync(http, Act.NewRecoveryCodes, Making, ct)) return Results.LocalRedirect(New + "?wrong=1");
            await paper.MakeAsync(http, http.Who().Session, http.Who().Account, ct);
            return Results.LocalRedirect(Codes);
        });

        pages.MapGet(Codes, async (HttpContext http, PaperCodes paper, AccountsDbContext db, CancellationToken ct) =>
        {
            var (session, account) = http.Who();
            var (shown, username) = (paper.Of(http, session), account.Username);
            if (shown is null || username is null)
            {
                // Their first, or after getting back in: they've just shown who they are, and have none that work but these.
                if (!account.NeedsCodes) return Results.LocalRedirect(New);
                (shown, username) = await paper.MakeAsync(http, session, account, ct);
            }

            return StrictPages.Page<TenCodes>(new { shown.Codes, Username = username, KeepsOld = account.RecoveredAt is not null, IsFirst = await IsFirstAsync(db, account, ct) });
        });
        pages.MapGet(Check, async (string? wrong, HttpContext http, PaperCodes paper, AccountsDbContext db, CancellationToken ct) => paper.Of(http, http.Who().Session) is { } shown
            ? StrictPages.Page<TypeOneBack>(new { shown.Asked, Wrong = wrong is not null, IsFirst = await IsFirstAsync(db, http.Who().Account, ct) }) : Results.LocalRedirect(Codes));
        pages.MapPost(Check, async ([FromForm(Name = Token)] string? _, [FromForm] string? code, HttpContext http, PaperCodes paper, CancellationToken ct) =>
        {
            var (session, account) = http.Who();
            if (paper.Of(http, session) is not { } shown) return Results.LocalRedirect(Codes);
            return Results.LocalRedirect(!await paper.KeepAsync(http, shown, session, account, code, ct) ? Check + "?wrong=1" : account.NeedsCodes ? "/" : AccountPages.Account);
        });
    }

    /// <summary>The last of the three steps that begin a new Foyer.</summary>
    private static async Task<bool> IsFirstAsync(AccountsDbContext db, Account account, CancellationToken ct) => account is { RunsFoyer: true, NeedsCodes: true } && !await db.RecoveryCodes.AnyAsync(c => c.AccountId == account.Id, ct);
}
