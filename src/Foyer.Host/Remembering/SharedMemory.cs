using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Distributed;

namespace Foyer.Host.Remembering;

/// <summary>
/// What HomeMemory has behind it when there's Valkey, or another store that every container reaches. Each thing is locked and signed with Foyer's own keys together with the name it's under (ADR-0028, section 7), so whoever can read
/// the store learns no more than that a home has something, and whoever can write there can't pass anything off as Foyer's or as another home's.
/// While it's away, or the containers don't share their keys, it's as if nothing were there. That's said once, and nobody waits for it.
/// </summary>
/// <param name="isConnected">Whether it's there just now, without asking it.</param>
/// <param name="keys">Asked for late, as is the log: both go by settings, and those are remembered too.</param>
internal sealed class SharedMemory(IDistributedCache store, Func<bool> isConnected, Func<IDataProtectionProvider> keys, Func<ILoggerFactory> logs) : IDistributedCache
{
    /// <summary>The cache's own: when a tag was last forgotten. Not knowing mustn't read as never.</summary>
    private const string OfTags = "__MSFT_HCT__";
    private const string Mark = "foyer/keys";
    /// <summary>A mark nobody renews was written by a container that has gone, perhaps with keys that are gone too.</summary>
    internal static readonly TimeSpan MarkLasts = TimeSpan.FromMinutes(5);
    /// <summary>A page would wait longer for more than this than to work it out.</summary>
    private const int Most = 4 << 20;
    private const int Named = 32;

    private readonly Lazy<IDataProtector> protector = new(() => keys().CreateProtector("foyer", "memory"));
    private readonly Lazy<ILogger> log = new(() => logs().CreateLogger<SharedMemory>());
    private int state;

    private enum State { Unknown, InUse, Away, OtherKeys }

    public bool IsInUse => Volatile.Read(ref state) == (int)State.InUse;

    /// <summary>Whether the store is there and every container that uses it has the same keys. Each leaves a short-lived mark there, locked like the rest, and renews the one it finds.</summary>
    public async Task LookAsync(CancellationToken ct)
    {
        try
        {
            if (!isConnected()) throw new AwayException();
            var there = await store.GetAsync(Mark, ct);
            if (there is null)
            {
                // Two containers that find none both leave theirs, and both read back whichever was last.
                await store.SetAsync(Mark, Lock(Mark, [1]), new() { AbsoluteExpirationRelativeToNow = MarkLasts }, ct);
                there = await store.GetAsync(Mark, ct) ?? throw new AwayException();
            }

            if (Open(Mark, there) is null)
            {
                Become(State.OtherKeys);
                return;
            }

            await store.SetAsync(Mark, there, new() { AbsoluteExpirationRelativeToNow = MarkLasts }, ct);
            Become(State.InUse);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Become(State.Away, e);
        }
    }

    private void Become(State now, Exception? why = null)
    {
        var before = (State)Interlocked.Exchange(ref state, (int)now);
        if (before == now) return;
        // Only the kind of failure: an address or a password could be in its words.
        if (now == State.Away) log.Value.LogWarning("Valkey doesn't answer ({Why}), so Foyer remembers in this container's memory alone and reads the rest from the database. Nothing is lost. It's tried again every little while.", why?.GetType().Name);
        else if (now == State.OtherKeys)
            log.Value.LogError("Another container that uses this Valkey has other keys, so neither could open what the other keeps there. This one remembers in its own memory alone. Give every container the same folder for DataProtection__KeysPath, and each Foyer a Valkey of its own.");
        else if (before != State.Unknown) log.Value.LogInformation("Foyer remembers in Valkey again.");
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        if (!MayTry())
        {
            // Then everything from before counts as forgotten, which only means it's read again.
            if (IsOfTags(key)) throw new AwayException();
            return null;
        }

        try
        {
            return await store.GetAsync(key, token) is { } there ? Open(key, there) ?? (IsOfTags(key) ? throw new AwayException() : null) : null;
        }
        catch (Exception e) when (e is not AwayException && !token.IsCancellationRequested)
        {
            Become(State.Away, e);
            if (IsOfTags(key)) throw new AwayException();
            return null;
        }
    }

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        value.Length > Most ? Task.CompletedTask : TryAsync(() => store.SetAsync(key, Lock(key, value), options, token), token);

    public Task RemoveAsync(string key, CancellationToken token = default) => TryAsync(() => store.RemoveAsync(key, token), token);
    public Task RefreshAsync(string key, CancellationToken token = default) => TryAsync(() => store.RefreshAsync(key, token), token);

    private async Task TryAsync(Func<Task> what, CancellationToken ct)
    {
        if (!MayTry()) return;
        try
        {
            await what();
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Become(State.Away, e);
        }
    }

    private bool MayTry() => IsInUse && isConnected();
    private static bool IsOfTags(string key) => key.StartsWith(OfTags, StringComparison.Ordinal);

    private byte[] Lock(string key, byte[] value) => protector.Value.Protect([.. SHA256.HashData(Encoding.UTF8.GetBytes(key)), .. value]);

    /// <summary>Null for what these keys didn't write, or wrote under another name.</summary>
    private byte[]? Open(string key, byte[] there)
    {
        try
        {
            var open = protector.Value.Unprotect(there);
            return open.Length >= Named && CryptographicOperations.FixedTimeEquals(open.AsSpan(0, Named), SHA256.HashData(Encoding.UTF8.GetBytes(key))) ? open[Named..] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    // The cache never asks these.
    public byte[]? Get(string key) => GetAsync(key).GetAwaiter().GetResult();
    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => SetAsync(key, value, options).GetAwaiter().GetResult();
    public void Refresh(string key) => RefreshAsync(key).GetAwaiter().GetResult();
    public void Remove(string key) => RemoveAsync(key).GetAwaiter().GetResult();
}

/// <summary>Said by Foyer already, so nobody logs it again.</summary>
internal sealed class AwayException() : Exception("What's shared between containers isn't there just now."), IAlreadySaid;
