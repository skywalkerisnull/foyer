using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;

namespace Foyer.Host.Accounts;

/// <summary>When a key that signs tokens is made, used and forgotten (docs/design/accounts.md, "Keys"). OpenIddict takes what it's given and changes none by itself.</summary>
internal static class KeyRules
{
    public static readonly TimeSpan Used = TimeSpan.FromDays(90), ShownBefore = TimeSpan.FromDays(1), ShownAfter = TimeSpan.FromDays(14);

    /// <summary>The one that signs. Null when there's none yet.</summary>
    public static SigningKeyEntity? Signs(IEnumerable<SigningKeyEntity> keys, DateTimeOffset now) => keys.Where(k => k.UsedFrom <= now).MaxBy(k => k.UsedFrom);

    /// <summary>When the next one is to be used from: at once if there's none, and otherwise a day after everyone can have seen it. Null while there's nothing to make.</summary>
    public static DateTimeOffset? Next(IReadOnlyCollection<SigningKeyEntity> keys, DateTimeOffset now)
    {
        if (Signs(keys, now) is not { } signs) return now;
        if (keys.Any(k => k.UsedFrom > now) || now < signs.UsedFrom + Used - ShownBefore) return null;
        return now + ShownBefore;
    }

    /// <summary>Those nothing that still counts was signed with: another took over two weeks ago.</summary>
    public static IReadOnlyList<SigningKeyEntity> Done(IReadOnlyCollection<SigningKeyEntity> keys, DateTimeOffset now) =>
        [.. keys.Where(k => keys.Any(after => after.UsedFrom > k.UsedFrom && after.UsedFrom + ShownAfter <= now))];
}

/// <summary>
/// The keys as this container has them. They're in <c>accounts.signing_keys</c>, encrypted with Foyer's own. Nothing here goes by the clock: whether there's another is looked at when the provider is asked
/// something, once a second at most, and that's also when a new one is made.
/// </summary>
internal sealed class SigningKeys(IServiceScopeFactory scopes, IDataProtectionProvider keys, TimeProvider clock, ILogger<SigningKeys> log) : IOptionsChangeTokenSource<OpenIddictServerOptions>, IConfigureOptions<OpenIddictServerOptions>, IPostConfigureOptions<OpenIddictServerOptions>, IDisposable
{
    private static readonly TimeSpan LookedAt = TimeSpan.FromSeconds(1);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.accounts.signing-key.v1");
    private readonly SemaphoreSlim one = new(1);
    private CancellationTokenSource changed = new();
    private long looked = long.MinValue;
    /// <summary>The one that signs first, then the others that are shown.</summary>
    private volatile IReadOnlyList<SigningCredentials> there = [];

    public string? Name => Options.DefaultName;
    public IChangeToken GetChangeToken() => new CancellationChangeToken(Volatile.Read(ref changed).Token);

    /// <summary>Makes what's missing and takes up what's new, whichever container made it.</summary>
    public async Task LookAsync(CancellationToken ct)
    {
        if (Lately()) return;
        await one.WaitAsync(ct);
        try
        {
            if (Lately()) return;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
            var now = clock.GetUtcNow();
            var kept = await db.SigningKeys.AsNoTracking().ToListAsync(ct);
            if (KeyRules.Next(kept, now) is not null || KeyRules.Done(kept, now).Count > 0 || kept.Any(k => Open(k) is null)) kept = await ChangeAsync(db, ct);
            TakeUp([.. kept.OrderByDescending(k => k == KeyRules.Signs(kept, now)).ThenByDescending(k => k.UsedFrom).Select(k => Open(k)!)]);
            Volatile.Write(ref looked, clock.GetTimestamp());
        }
        finally
        {
            one.Release();
        }
    }

    private bool Lately() => Volatile.Read(ref looked) is var at && at != long.MinValue && clock.GetElapsedTime(at) < LookedAt;

    /// <summary>One container at a time. What another did meanwhile is read first.</summary>
    private async Task<List<SigningKeyEntity>> ChangeAsync(AccountsDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.TakeTurnAsync("accounts.signing_keys", ct);
        var now = clock.GetUtcNow();
        var kept = await db.SigningKeys.AsNoTracking().ToListAsync(ct);
        var unreadable = kept.Where(k => Open(k) is null).ToList();
        if (unreadable.Count > 0) log.LogWarning("{Count} of the keys that sign Foyer's tokens can't be read with the keys Foyer has now, so they're made anew. Everyone signs in again.", unreadable.Count);
        var gone = KeyRules.Done(kept, now).Concat(unreadable).Select(k => k.Id).ToList();
        await db.SigningKeys.Where(k => gone.Contains(k.Id)).ExecuteDeleteAsync(ct);
        kept.RemoveAll(k => gone.Contains(k.Id));
        if (KeyRules.Next(kept, now) is { } from) kept.Add(await AddAsync(db, now, from, ct));
        await transaction.CommitAsync(ct);
        return kept;
    }

    private async Task<SigningKeyEntity> AddAsync(AccountsDbContext db, DateTimeOffset now, DateTimeOffset from, CancellationToken ct)
    {
        using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = new SigningKeyEntity { Id = Guid.NewGuid(), Secret = protector.Protect(Convert.ToBase64String(made.ExportPkcs8PrivateKey())), MadeAt = now, UsedFrom = from };
        await db.BulkInsertAsync([key], ct);
        return key;
    }

    /// <summary>One may have got out: a new one now, and the others forgotten, in the caller's transaction.</summary>
    public async Task AllNewAsync(AccountsDbContext db, CancellationToken ct)
    {
        await db.TakeTurnAsync("accounts.signing_keys", ct);
        await db.SigningKeys.ExecuteDeleteAsync(ct);
        var now = clock.GetUtcNow();
        await AddAsync(db, now, now, ct);
    }

    private void TakeUp(IReadOnlyList<SigningCredentials> now)
    {
        if (now.Select(c => c.Key.KeyId).SequenceEqual(there.Select(c => c.Key.KeyId))) return;
        there = now;
        // Whoever asked for the options before is told, and the next to ask gets them with these.
        using var before = Interlocked.Exchange(ref changed, new CancellationTokenSource());
        before.Cancel();
    }

    private SigningCredentials? Open(SigningKeyEntity key)
    {
        // Each is opened once: whoever is signing with one now must be able to go on.
        if (there.FirstOrDefault(c => c.Key.KeyId == key.Id.ToString("N")) is { } open) return open;
        try
        {
            var made = ECDsa.Create();
            made.ImportPkcs8PrivateKey(Convert.FromBase64String(protector.Unprotect(key.Secret)), out _);
            return new SigningCredentials(new ECDsaSecurityKey(made) { KeyId = key.Id.ToString("N") }, SecurityAlgorithms.EcdsaSha256);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public void Configure(OpenIddictServerOptions options) => options.SigningCredentials.AddRange(there);

    /// <summary>After OpenIddict's own, which sorts them by kind and would sign with any.</summary>
    public void PostConfigure(string? name, OpenIddictServerOptions options)
    {
        if (there is [var signs, ..] && options.SigningCredentials.Remove(signs)) options.SigningCredentials.Insert(0, signs);
    }

    public void Dispose()
    {
        one.Dispose();
        changed.Dispose();
    }
}
