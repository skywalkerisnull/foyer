using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Foyer.Host.Accounts;

/// <summary>Identity's manager, with recovery codes of our own: 80 random bits, where its own have fewer than 50.</summary>
internal sealed class AccountManager(IUserStore<Account> store, IOptions<IdentityOptions> options, IPasswordHasher<Account> hasher, IEnumerable<IUserValidator<Account>> accounts, IEnumerable<IPasswordValidator<Account>> passwords,
    ILookupNormalizer normalizer, IdentityErrorDescriber errors, IServiceProvider services, ILogger<UserManager<Account>> log, TimeProvider clock) : AspNetUserManager<Account>(store, options, hasher, accounts, passwords, normalizer, errors, services, log)
{
    /// <summary>What everyone gets to write down.</summary>
    public const int RecoveryCodes = 10;

    /// <summary>A new account, not saved yet.</summary>
    public Account New(string name, string? username = null) => new() { Id = Guid.NewGuid(), Subject = Guid.NewGuid().ToString("N"), Name = name.Trim(), Username = username, MadeAt = clock.GetUtcNow() };

    /// <summary>The app's secret, for the account as it's saved next.</summary>
    public Task SetAppAsync(Account user, string secret, CancellationToken ct) => ((IUserAuthenticatorKeyStore<Account>)Store).SetAuthenticatorKeyAsync(user, secret, ct);

    /// <summary>Whether these are the numbers their app shows now, and for the first time. However they're typed: "123 456" too.</summary>
    public async Task<bool> IsAppsAsync(Account user, string? numbers) =>
        numbers is { Length: < 20 } && new string([.. numbers.Where(char.IsAsciiDigit)]) is { Length: 6 } six && await VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, six);

    protected override string CreateTwoFactorRecoveryCode() => TypedCode.New();
}

/// <summary>What an account may be called, and how long a password may be. What makes a good one beyond that isn't asked about: rules about kinds of character make worse ones.</summary>
internal sealed partial class AccountRules : IUserValidator<Account>, IPasswordValidator<Account>
{
    public const int NameMax = 60, UsernameMax = 40, PasswordMin = 12, PasswordMax = 128;

    public Task<IdentityResult> ValidateAsync(UserManager<Account> manager, Account user) => Task.FromResult(
        user.Name.Trim().Length is 0 or > NameMax ? No("Name", $"A name has 1 to {NameMax} letters.")
        // None is right for somebody who signs in with a passkey.
        : user.Username is { } username && !IsUsername(username) ? No("Username", $"A username has 2 to {UsernameMax} letters, figures, dots, dashes or underscores.")
        : IdentityResult.Success);

    public Task<IdentityResult> ValidateAsync(UserManager<Account> manager, Account user, string? password) =>
        Task.FromResult(password?.Length > PasswordMax ? No("Password", $"A password has {PasswordMax} characters at most.") : IdentityResult.Success);

    public static bool IsUsername(string said) => Username().IsMatch(said);

    private static IdentityResult No(string code, string why) => IdentityResult.Failed(new IdentityError { Code = code, Description = why });

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{1,39}\z")]
    private static partial Regex Username();
}

/// <summary>An authenticator app's code, checked by Identity and good once. By itself Identity takes one again and again for about two and a half minutes.</summary>
internal sealed class OnceAuthenticator(Spent spent) : AuthenticatorTokenProvider<Account>
{
    // Identity takes the two before and the two after the one of this half minute.
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(5);

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<Account> manager, Account user) =>
        int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var code) && await base.ValidateAsync(purpose, token, manager, user)
        && await spent.OnceAsync("app-code", $"{user.Id} {code}", Lasts, CancellationToken.None);
}
