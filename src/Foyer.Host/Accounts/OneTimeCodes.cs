using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Accounts;

/// <summary>Codes that are good once, until an hour. Only their hash is kept: whoever reads the table can't use one.</summary>
public sealed class OneTimeCodes(AccountsDbContext db, TimeProvider clock)
{
    /// <summary>The first person of a home that runs alone: shown by <c>foyer first-code</c> on the server.</summary>
    public const string First = "first";
    public static readonly TimeSpan FirstLasts = TimeSpan.FromMinutes(30);

    /// <summary>A new one. Any before it for the same purpose, and about the same person, is good for nothing from now on. In the caller's transaction, if there is one.</summary>
    public async Task<string> MakeAsync(string purpose, TimeSpan lasts, CancellationToken ct, Guid? madeBy = null, Guid? about = null, string? replaces = null)
    {
        var (code, now) = (TypedCode.New(), clock.GetUtcNow());
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.TakeTurnAsync("accounts.one_time_codes", ct);
        await db.OneTimeCodes.Where(c => (c.Purpose == purpose && c.About == about) || c.EndsAt <= now).ExecuteDeleteAsync(ct);
        await db.BulkInsertAsync([new OneTimeCodeEntity { Id = Guid.CreateVersion7(), Purpose = purpose, Hash = Hashes.Of(purpose, code), MadeBy = madeBy, About = about, Replaces = replaces, MadeAt = now, EndsAt = now + lasts }], ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return code;
    }

    /// <summary>Whether it's good still. Nothing is done by it: what it's for asks again, and uses it, with <see cref="TakeAsync"/>.</summary>
    public async Task<bool> IsGoodAsync(string purpose, string? typed, CancellationToken ct) => await FindAsync(purpose, typed, ct) is not null;

    /// <summary>The same, and who made it about whom.</summary>
    public async Task<OneTimeCodeEntity?> FindAsync(string purpose, string? typed, CancellationToken ct)
    {
        if (TypedCode.Read(typed) is not { } code) return null;
        var (hash, now) = (Hashes.Of(purpose, code), clock.GetUtcNow());
        return await db.OneTimeCodes.AsNoTracking().FirstOrDefaultAsync(c => c.Hash == hash && c.Purpose == purpose && c.UsedAt == null && c.EndsAt > now, ct);
    }

    /// <summary>One that was taken for something that wasn't done after all.</summary>
    public Task GiveBackAsync(string purpose, string? typed, CancellationToken ct)
    {
        var hash = Hashes.Of(purpose, TypedCode.Read(typed) ?? "");
        return db.OneTimeCodes.Where(c => c.Hash == hash && c.Purpose == purpose).ExecuteUpdateAsync(c => c.SetProperty(x => x.UsedAt, (DateTimeOffset?)null), ct);
    }

    /// <summary>Whether it was good. It isn't any more: of two who type it at once, one is let in. In the caller's transaction, if there is one, so that what it's for and its use are one.</summary>
    public async Task<bool> TakeAsync(string purpose, string? typed, CancellationToken ct)
    {
        if (TypedCode.Read(typed) is not { } code) return false;
        var (hash, now) = (Hashes.Of(purpose, code), clock.GetUtcNow());
        return await db.OneTimeCodes.Where(c => c.Hash == hash && c.Purpose == purpose && c.UsedAt == null && c.EndsAt > now).ExecuteUpdateAsync(c => c.SetProperty(x => x.UsedAt, now), ct) == 1;
    }
}

/// <summary>What may be used once: an authenticator app's code, and the answer a passkey gave. Nothing is written until it's used, so a stranger who only asks fills no table.</summary>
public sealed class Spent(AccountsDbContext db, TimeProvider clock)
{
    /// <summary>Whether this is the first time. Of two at once, in any container, one is.</summary>
    /// <param name="purpose">What kind of thing it is.</param>
    /// <param name="value">The thing.</param>
    /// <param name="lasts">How long it would still be good, if it weren't for this.</param>
    /// <param name="ct">Stops it.</param>
    public async Task<bool> OnceAsync(string purpose, string value, TimeSpan lasts, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Spent.Where(s => s.EndsAt <= now).ExecuteDeleteAsync(ct);
        return await db.InsertMissingAsync(new SpentEntity { Hash = Hashes.Of(purpose, value), EndsAt = now + lasts }, ct) == 1;
    }
}
