using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer;

/// <summary>
/// Goes with a call one of our containers makes to another, so that the front doesn't count it as one from outside: a page of a part's own container asks the front several things, all from one
/// address. Made with the keys the containers share. It says nothing of who's asking, and lets nobody in anywhere.
/// </summary>
public sealed class OwnCall(IDataProtectionProvider keys, TimeProvider clock)
{
    public const string Header = "X-Foyer-Own-Call";
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(10);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.own-call.v1");
    private sealed record Made(string Word, DateTimeOffset At);
    private volatile Made? made;
    /// <summary>The last that was one of ours, as the same comes with each call for minutes.</summary>
    private volatile Made? known;

    public string Word()
    {
        var now = clock.GetUtcNow();
        if (made is { } one && now - one.At < Lasts / 2) return one.Word;
        return (made = new(protector.Protect(now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)), now)).Word;
    }

    public bool Is(string? word)
    {
        // Ours are about 150 characters.
        if (word is not { Length: > 0 and < 500 }) return false;
        if (known is { } one && one.Word == word) return InTime(one.At);
        try
        {
            if (!long.TryParse(protector.Unprotect(word), System.Globalization.CultureInfo.InvariantCulture, out var seconds) || !InTime(DateTimeOffset.FromUnixTimeSeconds(seconds))) return false;
            known = new(word, DateTimeOffset.FromUnixTimeSeconds(seconds));
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private bool InTime(DateTimeOffset at) => (clock.GetUtcNow() - at).Duration() < Lasts;
}
