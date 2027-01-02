using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>What was wrong with a password or the username beside it.</summary>
public enum Refusal
{
    None,
    Username,
    Short,
    Long,
    Stolen,
}

/// <summary>
/// Choosing a password and adding an authenticator app, which are never one without the other. Between the pages both are in that browser alone, closed, and the password only as its hash: nothing is saved until
/// the app's first numbers are right.
/// </summary>
internal sealed class NewPasswords(AccountsDbContext db, AccountManager accounts, IPasswordHasher<Account> hasher, SlowHashes slow, StolenPasswords stolen, ClosedCookies cookies, Spent spent)
{
    internal const string Cookie = "password";

    /// <summary>To find the app, or to get one first.</summary>
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(30);

    /// <param name="Id">Saved once.</param>
    /// <param name="For">Whose: an account's session, or one who has no account yet. It's good for nobody else.</param>
    /// <param name="Username">What goes with it.</param>
    /// <param name="Hash">Empty until they've chosen one.</param>
    /// <param name="Secret">What the app and Foyer will both know.</param>
    /// <param name="Says">What's known of the password.</param>
    internal sealed record Chosen(Guid Id, string For, string Username, string Hash, string Secret, PasswordSays Says);

    public Chosen? Of(HttpContext http, string whose) => cookies.Of<Chosen>(http, Cookie) is { } chosen && chosen.For == whose ? chosen : null;

    /// <summary>They may choose one: they've shown who they are, or are only now becoming somebody.</summary>
    public Chosen Begin(HttpContext http, string whose, string username)
    {
        var begun = new Chosen(Guid.NewGuid(), whose, username, "", accounts.GenerateNewAuthenticatorKey(), PasswordSays.Fine);
        cookies.Keep(http, Cookie, begun, Lasts);
        return begun;
    }

    public async Task<Refusal> ChooseAsync(HttpContext http, Chosen chosen, string? username, string? password, CancellationToken ct)
    {
        var name = username?.Trim() ?? "";
        if (!AccountRules.IsUsername(name)) return Refusal.Username;
        if (password is not { Length: >= AccountRules.PasswordMin }) return Refusal.Short;
        if (password.Length > AccountRules.PasswordMax) return Refusal.Long;
        var says = await stolen.OfAsync(password, ct);
        if (says == PasswordSays.Stolen) return Refusal.Stolen;
        var hash = await slow.DoAsync(() => hasher.HashPassword(null!, password), ct);
        cookies.Keep(http, Cookie, chosen with { Username = name, Hash = hash, Says = says }, Lasts);
        return Refusal.None;
    }

    /// <summary>What an authenticator app reads, from a link or from the square.</summary>
    public static string Link(Chosen chosen) => $"otpauth://totp/Foyer:{Uri.EscapeDataString(chosen.Username)}?secret={chosen.Secret}&issuer=Foyer";

    /// <summary>Saves both, in the caller's transaction, which is to be given up when this says false: the numbers weren't right.</summary>
    /// <param name="account">Followed by this request's context.</param>
    /// <param name="chosen">What they chose.</param>
    /// <param name="numbers">What the app shows.</param>
    /// <param name="ct">Stops it.</param>
    public async Task<bool> SaveAsync(Account account, Chosen chosen, string? numbers, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Saved only with a transaction that can be given up.");
        if (chosen.Hash.Length == 0 || !await spent.OnceAsync("new-password", chosen.Id.ToString("N"), Lasts, ct)) return false;
        (account.PasswordHash, account.PasswordSays) = (chosen.Hash, chosen.Says);
        await accounts.SetAppAsync(account, chosen.Secret, ct);
        return (await accounts.UpdateAsync(account)).Succeeded && await accounts.IsAppsAsync(account, numbers);
    }

    /// <summary>Takes the password and the app away together. False when there's no other way in.</summary>
    public async Task<bool> RemoveAsync(Account account, CancellationToken ct)
    {
        await db.Accounts.AsNoTracking().Where(a => a.Id == account.Id).ForUpdate().FirstOrDefaultAsync(ct);
        if (!await db.Passkeys.AnyAsync(p => p.AccountId == account.Id, ct)) return false;
        await DropAsync(account.Id, ct);
        return true;
    }

    internal async Task DropAsync(Guid account, CancellationToken ct)
    {
        await db.AuthenticatorKeys.Where(k => k.AccountId == account).ExecuteDeleteAsync(ct);
        await db.Accounts.Where(a => a.Id == account)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.PasswordHash, (string?)null).SetProperty(x => x.PasswordSays, PasswordSays.Fine).SetProperty(x => x.Version, x => x.Version + 1), ct);
    }

    public static void Forget(HttpContext http) => ClosedCookies.Forget(http, Cookie);
}
