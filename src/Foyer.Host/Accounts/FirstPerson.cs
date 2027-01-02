using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>
/// The first person of a Foyer that runs alone: whoever can type a command on its server (docs/design/accounts.md). Between its pages, what they've said is in a cookie only Foyer can read. Nothing
/// is saved and the code isn't used until their passkey is made: then it's all done together, or none of it is.
/// </summary>
internal sealed class FirstPerson(AccountsDbContext db, AccountManager accounts, OneTimeCodes codes, Passkeys passkeys, NewPasswords passwords, PersonDirectory people, ClosedCookies cookies, FirstPerson.Somebody somebody, IConfiguration configuration, TimeProvider clock)
{
    internal const string Cookie = "first";

    /// <summary>Who they'll be. The ids are made once, so that done again after a failure it's the same person and not a second one.</summary>
    internal sealed record Begun(string Code, Guid Id, string Subject, string Name);

    /// <summary>That somebody has an account. Nobody's is ever the last to go, so once it's so it stays so, and every stranger at the sign-in page is a question less for the one connection there is.</summary>
    internal sealed class Somebody
    {
        private volatile bool here;
        public bool IsHere { get => here; set => here = value; }
    }

    /// <summary>Whether there's still to be one.</summary>
    public async Task<bool> IsToComeAsync(CancellationToken ct) => !somebody.IsHere && !(somebody.IsHere = await db.Accounts.AnyAsync(ct));

    /// <summary>They typed the code. False when it isn't good.</summary>
    public async Task<bool> BeginAsync(HttpContext http, string? typed, CancellationToken ct)
    {
        if (!await codes.IsGoodAsync(OneTimeCodes.First, typed, ct)) return false;
        Keep(http, new(typed!, Guid.NewGuid(), Guid.NewGuid().ToString("N"), ""));
        return true;
    }

    /// <summary>False when it's no name.</summary>
    public bool Name(HttpContext http, Begun begun, string? said)
    {
        if (said?.Trim() is not { Length: > 0 and <= PeopleRules.NameMax } name) return false;
        Keep(http, begun with { Name = name });
        return true;
    }

    public Begun? Of(HttpContext http) => cookies.Of<Begun>(http, Cookie);

    /// <summary>What their browser is to make the passkey from.</summary>
    public Task<string> AskAsync(HttpContext http, Begun begun) => passkeys.AskToMakeAsync(http, New(begun));

    /// <summary>The account, its passkey and their place in the home, as its first adult. Null when the code has been used or is over, somebody has an account by now, or the passkey isn't good.</summary>
    public async Task<Shown?> MakeAsync(HttpContext http, Begun begun, string answer, string device, CancellationToken ct)
    {
        byte[]? id = null;
        return await MakeAsync(http, begun, New(begun), async a => (id = await passkeys.AddAsync(http, a, answer, device, ct)) is not null, ct) is { } account ? Shown.ByPasskey(account, id!) : null;
    }

    /// <summary>The same with a password and an app, and the username they chose with it.</summary>
    public async Task<Shown?> MakeAsync(HttpContext http, Begun begun, NewPasswords.Chosen chosen, string? numbers, CancellationToken ct)
    {
        var account = New(begun);
        account.Username = chosen.Username;
        return await MakeAsync(http, begun, account, a => passwords.SaveAsync(a, chosen, numbers, ct), ct) is { } made ? Shown.ByPassword(made) : null;
    }

    private async Task<Account?> MakeAsync(HttpContext http, Begun begun, Account account, Func<Account, Task<bool>> wayIn, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One at a time, so that of two codes, or two who typed the same, one makes the first account and the other finds there is one.
        await db.TakeTurnAsync("accounts.first", ct);
        if (!await IsToComeAsync(ct) || !await codes.TakeAsync(OneTimeCodes.First, begun.Code, ct)) return null;
        // Whoever can type on the server runs Foyer.
        (account.RunsFoyer, account.NeedsCodes) = (true, true);
        if (!(await accounts.CreateAsync(account)).Succeeded || !await wayIn(account)) return null;
        // In the home's own tables, by another connection. Before the other is saved: a person nobody can sign in as yet is found again the next time, and an account with no place would be the first one for good.
        await people.FirstAsync(new SignIn(account.Subject, account.Name, true, AccountsSetup.PublicAddress(configuration).AbsoluteUri), ct);
        await transaction.CommitAsync(ct);
        ClosedCookies.Forget(http, Cookie);
        return account;
    }

    private Account New(Begun begun) => new() { Id = begun.Id, Subject = begun.Subject, Name = begun.Name, Username = Usernames.From(begun.Name, _ => false), MadeAt = clock.GetUtcNow() };

    private void Keep(HttpContext http, Begun begun) => cookies.Keep(http, Cookie, begun, OneTimeCodes.FirstLasts);
}
