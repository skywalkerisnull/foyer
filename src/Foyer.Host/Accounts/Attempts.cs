using Foyer.Host.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Why somebody has to wait before another try.</summary>
public enum Waits
{
    /// <summary>Wrong too often for this name, from here.</summary>
    ForThisName,
    /// <summary>Wrong too often today for this name from everywhere: a password is only taken on a device it has signed in on.</summary>
    ForTheDay,
    /// <summary>Too many different names from one address.</summary>
    ForTheAddress,
    /// <summary>Somebody is getting back in with a code from paper, and nothing else opens the account meanwhile (<see cref="Recovery"/>).</summary>
    BeingRecovered,
    /// <summary>The paper was used a while ago by somebody who never finished.</summary>
    AfterRecovery,
    /// <summary>Whoever let them back in is getting back in to their own account, and until that's done nobody can say whether they still may (<see cref="LetBackIn.SettleAsync"/>).</summary>
    ForWhoeverLetThemIn,
}

/// <param name="Why">What it's for.</param>
/// <param name="Lasts">How long it still is.</param>
/// <param name="Wrong">How many wrong tries there have been, for <see cref="Waits.ForThisName"/>.</param>
/// <param name="Known">Whether this browser is one the account has signed in on, so that a passkey is likely here.</param>
public sealed record Waiting(Waits Why, TimeSpan Lasts, int Wrong, bool Known);

/// <summary>
/// Waits after wrong tries at a password, an app's numbers or a recovery code (docs/design/accounts.md). Each is counted as wrong before it's looked at, and taken back when it was right, so many sent at
/// once count as many. A name nobody has is counted just the same. Nothing runs by the clock: what's over is cleared by the next who tries.
/// </summary>
internal sealed class Attempts(AccountsDbContext db, KnownDevices devices, TimeProvider clock)
{
    /// <summary>The last of these is the first that brings a wait.</summary>
    public const int Free = 5;
    /// <summary>For one name from everywhere. It never holds a known device, a recovery code or a passkey, as a stranger can bring it about.</summary>
    public const int InADay = 100;
    /// <summary>Different names from one address.</summary>
    public const int NamesInAnHour = 20;

    private static readonly TimeSpan Day = TimeSpan.FromDays(1), Hour = TimeSpan.FromHours(1);

    /// <summary>One try, for taking back.</summary>
    /// <param name="Whose">What it's counted for.</param>
    /// <param name="Until">The wait it brought.</param>
    /// <param name="All">The name from everywhere, when it's counted there.</param>
    /// <param name="Address">The address, when the name was new to it.</param>
    /// <param name="Wait">What to say if it's wrong: null when the next may come at once.</param>
    internal sealed record Try(byte[] Whose, DateTimeOffset? Until, byte[]? All, byte[]? Address, Waiting? Wait);

    internal static TimeSpan? WaitAfter(int wrong) => wrong switch
    {
        < Free => null,
        Free => TimeSpan.FromMinutes(1),
        Free + 1 => TimeSpan.FromMinutes(5),
        Free + 2 => TimeSpan.FromMinutes(15),
        _ => Hour,
    };

    public static string Key(string? username) => (username ?? "").Trim().ToUpperInvariant();

    /// <summary>Somebody is about to try. Either the one or the other: a try, or why not.</summary>
    /// <param name="http">Theirs.</param>
    /// <param name="username">As they typed it.</param>
    /// <param name="guessable">A password or an app's numbers, which could be guessed by many addresses together. A recovery code couldn't.</param>
    /// <param name="ct">Stops it.</param>
    public async Task<(Try? Go, Waiting? Wait)> BeginAsync(HttpContext http, string? username, bool guessable, CancellationToken ct)
    {
        var (name, now, address) = (Key(username), clock.GetUtcNow(), RequestLimits.Address(http.Connection.RemoteIpAddress));
        var device = await devices.OfAsync(http, ct) is { } owner && owner.UsernameKey == name ? KnownDevices.HashIn(http) : null;
        var known = device is not null;
        var (whose, all, from) = (Hashes.Of("tries", known ? "device\n" + Convert.ToHexString(device!) : $"name\n{address}\n{name}"), Hashes.Of("tries", "all\n" + name), Hashes.Of("tries", "address\n" + address));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync("accounts.attempts", ct);
        await db.Attempts.Where(a => a.EndsAt <= now).ExecuteDeleteAsync(ct);
        var there = await db.Attempts.AsNoTracking().Where(a => a.Hash == whose || a.Hash == all || a.Hash == from).ToListAsync(ct);
        AttemptEntity Of(byte[] hash, TimeSpan lasts) => there.Find(a => a.Hash.AsSpan().SequenceEqual(hash)) ?? new() { Hash = hash, EndsAt = now + lasts };
        var (mine, everywhere, names) = (Of(whose, Day), Of(all, Day), Of(from, Hour));
        // New to this address. What's been wrong here already has been counted there.
        var isNew = !known && mine.Wrong == 0;
        if (mine.Until > now) return (null, new(Waits.ForThisName, mine.Until.Value - now, mine.Wrong, known));
        if (guessable && !known && everywhere.Wrong >= InADay) return (null, new(Waits.ForTheDay, everywhere.EndsAt - now, 0, known));
        if (isNew && names.Wrong >= NamesInAnHour) return (null, new(Waits.ForTheAddress, names.EndsAt - now, 0, known));

        mine.Wrong++;
        mine.Until = now + WaitAfter(mine.Wrong);
        mine.EndsAt = now + Day;
        List<AttemptEntity> counted = [mine];
        if (guessable)
        {
            everywhere.Wrong++;
            counted.Add(everywhere);
        }

        if (isNew)
        {
            names.Wrong++;
            counted.Add(names);
        }

        await db.UpsertAllAsync(counted, ct);
        await transaction.CommitAsync(ct);
        return (new(whose, mine.Until, guessable ? all : null, isNew ? from : null, mine.Until is { } until ? new(Waits.ForThisName, until - now, mine.Wrong, known) : null), null);
    }

    /// <summary>It was right, so it isn't counted. The wrong ones before it still are, until they're signed in.</summary>
    public async Task TakeBackAsync(Try one, CancellationToken ct)
    {
        // The wait only if it's the one this try brought: another's, wrong meanwhile, holds.
        await db.Attempts.Where(a => a.Hash == one.Whose && a.Until == one.Until).ExecuteUpdateAsync(a => a.SetProperty(x => x.Until, (DateTimeOffset?)null), ct);
        await db.Attempts.Where(a => a.Wrong > 0 && (a.Hash == one.Whose || a.Hash == one.All || a.Hash == one.Address)).ExecuteUpdateAsync(a => a.SetProperty(x => x.Wrong, x => x.Wrong - 1), ct);
    }

    /// <summary>They're signed in, by the whole of a method: it starts from nought here.</summary>
    public async Task StartAgainAsync(Try last, CancellationToken ct)
    {
        await TakeBackAsync(last, ct);
        await db.Attempts.Where(a => a.Hash == last.Whose).ExecuteDeleteAsync(ct);
    }

    /// <summary>Whether somebody has tried this name so often today that a password is only taken on its own devices.</summary>
    public Task<bool> IsHeldAsync(Account account, CancellationToken ct)
    {
        var (all, now) = (Hashes.Of("tries", "all\n" + Key(account.Username)), clock.GetUtcNow());
        return db.Attempts.AnyAsync(a => a.Hash == all && a.Wrong >= InADay && a.EndsAt > now, ct);
    }
}
