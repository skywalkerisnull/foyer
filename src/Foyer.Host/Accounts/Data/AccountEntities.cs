namespace Foyer.Host.Accounts;

/// <summary>Somebody who can sign in, whichever homes they're in (ADR-0029). It says nothing of any home, and no part reads it.</summary>
public sealed class Account
{
    /// <summary>Inside the accounts alone. It's also what a passkey keeps of whose it is, so it says nothing of them.</summary>
    public Guid Id { get; set; }
    /// <summary>What a token calls them, in every home and for good. Random for a new account; one that came from another provider keeps what it had there.</summary>
    public required string Subject { get; set; }
    public required string Name { get; set; }
    /// <summary>Only for those who sign in with a password, or whose home made their account.</summary>
    public string? Username { get; set; }
    /// <summary>The same, as Identity looks it up.</summary>
    public string? UsernameKey { get; set; }
    public string? PasswordHash { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    /// <summary>They run Foyer, beside those <c>Foyer:RunBy</c> names. Given by the server's first code and its <c>foyer</c> command, and by no page. <see cref="Runners"/>.</summary>
    public bool RunsFoyer { get; set; }
    /// <summary>They have yet to write their recovery codes down. Until they have, signing in leads to them and no further.</summary>
    public bool NeedsCodes { get; set; }
    /// <summary>When a recovery code last let them in, until they've said what of the old is lost. Meanwhile no session from before it stands (<see cref="AccountSessions"/>).</summary>
    public DateTimeOffset? RecoveredAt { get; set; }
    /// <summary>When that began. Another code typed while it lasts is the same one going on, and makes it no longer (<see cref="Recovery"/>).</summary>
    public DateTimeOffset? RecoveryBegan { get; set; }
    /// <summary>When one that nobody finished was over, until they have new codes: somebody has used their paper, perhaps not them.</summary>
    public DateTimeOffset? RecoveryLeft { get; set; }
    /// <summary>The person in the home whose place this account has still to take, as an adult let them back in: written with the account and taken away once the home has it. <see cref="LetBackIn.SettleAsync"/>.</summary>
    public Guid? PlaceToTake { get; set; }
    /// <summary>Whose place it is until then, by subject. Somebody else by now, and it isn't taken.</summary>
    public string? PlaceTakenFrom { get; set; }
    /// <summary>The account of the adult who let them in.</summary>
    public Guid? LetInBy { get; set; }
    /// <summary>What's known of their password.</summary>
    public PasswordSays PasswordSays { get; set; }
    /// <summary>One more at each change, so that of two made at once the second is refused.</summary>
    public int Version { get; set; }
}

/// <summary>Whether a password is one that thieves have.</summary>
public enum PasswordSays : short
{
    /// <summary>Looked up, and it isn't in a known breach.</summary>
    Fine,
    /// <summary>The list couldn't be reached. It's asked at their next sign-in.</summary>
    NotLookedUp,
    /// <summary>It is, as a later look found. They choose another before anything else.</summary>
    Stolen,
}

/// <summary>A passkey: its public half, which opens nothing.</summary>
public sealed class PasskeyEntity
{
    public required byte[] Id { get; set; }
    public Guid AccountId { get; set; }
    public required byte[] PublicKey { get; set; }
    /// <summary>What its owner calls it.</summary>
    public string? Name { get; set; }
    /// <summary>What kind of device or password manager made it. Looked at by nobody: it's for showing.</summary>
    public byte[]? Aaguid { get; set; }
    public long SignCount { get; set; }
    public string[]? Transports { get; set; }
    public bool UserVerified { get; set; }
    /// <summary>Whether it can be on more than one device. One that can't goes with its phone.</summary>
    public bool BackupEligible { get; set; }
    public bool BackedUp { get; set; }
    public required byte[] AttestationObject { get; set; }
    public required byte[] ClientData { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>What an authenticator app and Foyer both know, encrypted with Foyer's keys.</summary>
public sealed class AuthenticatorKeyEntity
{
    public Guid AccountId { get; set; }
    public required string Secret { get; set; }
    public DateTimeOffset MadeAt { get; set; }
}

/// <summary>The password an account had when a code from paper was used, and its app. It's theirs again if nobody finishes that, and gone if somebody does (<see cref="Recovery"/>).</summary>
public sealed class PasswordAsideEntity
{
    public Guid AccountId { get; set; }
    public required string Hash { get; set; }
    public PasswordSays Says { get; set; }
    public required string Secret { get; set; }
    public DateTimeOffset MadeAt { get; set; }
}

/// <summary>One of the codes somebody wrote down, hashed as a password is.</summary>
public sealed class RecoveryCodeEntity
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public required string Hash { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A code somebody is given to type, good once and until an hour: its hash. <see cref="OneTimeCodes"/>.</summary>
public sealed class OneTimeCodeEntity
{
    public Guid Id { get; set; }
    public required string Purpose { get; set; }
    public required byte[] Hash { get; set; }
    /// <summary>The account of whoever made it, for what only counts while they may still give it.</summary>
    public Guid? MadeBy { get; set; }
    /// <summary>Whom it's about: a person at home.</summary>
    public Guid? About { get; set; }
    /// <summary>The subject whose place it gives away. It's good only while that's still who they sign in as, and is gone once that account signs in.</summary>
    public string? Replaces { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A browser signed in with an account, and when it last showed who it was. <see cref="AccountSessions"/>.</summary>
public sealed class SessionEntity
{
    /// <summary>What a token calls it: "sid".</summary>
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>How, in the words of RFC 8176.</summary>
    public required string[] Methods { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    public DateTimeOffset ProvedAt { get; set; }
    public DateTimeOffset UsedAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    /// <summary>What it's signed in on, as its browser said: "iPhone, Safari".</summary>
    public string? Device { get; set; }
    /// <summary>The browser it's in, as <see cref="DeviceEntity"/> has it. Ended from elsewhere, that browser is a stranger's again.</summary>
    public byte[]? KnownBy { get; set; }
    /// <summary>It was ended before its time.</summary>
    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>A browser an account has signed in on, by the hash of a word it has. <see cref="KnownDevices"/>.</summary>
public sealed class DeviceEntity
{
    public required byte[] Hash { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>When it was last signed in on.</summary>
    public DateTimeOffset UsedAt { get; set; }
}

/// <summary>A key that signs tokens, encrypted with Foyer's keys. <see cref="KeyRules"/>.</summary>
public sealed class SigningKeyEntity
{
    public Guid Id { get; set; }
    public required string Secret { get; set; }
    public DateTimeOffset MadeAt { get; set; }
    /// <summary>Until then it's only shown, so that every container knows it by the time it signs.</summary>
    public DateTimeOffset UsedFrom { get; set; }
}

/// <summary>What was used and mustn't be again, for as long as it would still be good: its hash. <see cref="Spent"/>.</summary>
public sealed class SpentEntity
{
    public required byte[] Hash { get; set; }
    public DateTimeOffset EndsAt { get; set; }
}

/// <summary>Wrong tries at a password, an app's code or a recovery code, by the hash of what they're counted for. <see cref="Attempts"/>.</summary>
public sealed class AttemptEntity
{
    public required byte[] Hash { get; set; }
    public int Wrong { get; set; }
    /// <summary>No other is looked at before this.</summary>
    public DateTimeOffset? Until { get; set; }
    /// <summary>It starts again from nought.</summary>
    public DateTimeOffset EndsAt { get; set; }
}
