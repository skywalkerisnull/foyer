using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer;

/// <summary>
/// Goes with every call Foyer makes to itself, in this container or another, and says which home it's for: inside, the address is always the same and says nothing. It's also how the front knows
/// not to count it as one from outside. Made with the keys the containers share, so a home can't be said from anywhere else. It says nothing of who's asking, and lets nobody in anywhere.
/// </summary>
public sealed class OwnCall(IDataProtectionProvider keys, TimeProvider clock)
{
    public const string Header = "X-Foyer-Own-Call";

    /// <summary>
    /// Beside it on what the front passes on to a part in another container, when that came from outside: it says which home it's for, and is no question of Foyer's own. It's a browser's or an app's, and is asked what
    /// theirs are asked. The front sets it whatever came, and it only ever makes somebody be asked more.
    /// </summary>
    public const string FromOutside = "X-Foyer-From-Outside";
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(10);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.own-call.v2");
    private sealed record Made(string Word, DateTimeOffset At, Guid Home);
    private volatile Made? made;
    /// <summary>The last that was one of ours, as the same comes with each call for minutes.</summary>
    private volatile Made? known;

    /// <summary>For the home this is being done for. Without one there's no call to make.</summary>
    public string Word()
    {
        var (now, home) = (clock.GetUtcNow(), CurrentHome.Id);
        if (made is { } one && one.Home == home && now - one.At < Lasts / 2) return one.Word;
        return (made = new(protector.Protect(string.Create(CultureInfo.InvariantCulture, $"{now.ToUnixTimeSeconds()} {home:N}")), now, home)).Word;
    }

    /// <summary>The home a call of ours is for. Null when it isn't one of ours.</summary>
    public Guid? Home(string? word)
    {
        // Ours are about 200 characters.
        if (word is not { Length: > 0 and < 500 }) return null;
        if (known is { } one && one.Word == word) return InTime(one.At) ? one.Home : null;
        try
        {
            if (protector.Unprotect(word).Split(' ') is not [var at, var whose] || !long.TryParse(at, CultureInfo.InvariantCulture, out var seconds) || !Guid.TryParseExact(whose, "N", out var home)
                || home == Guid.Empty || !InTime(DateTimeOffset.FromUnixTimeSeconds(seconds))) return null;
            known = new(word, DateTimeOffset.FromUnixTimeSeconds(seconds), home);
            return home;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private bool InTime(DateTimeOffset at) => (clock.GetUtcNow() - at).Duration() < Lasts;
}
