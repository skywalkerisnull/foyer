using Feeding.Data;
using Feeding.Models.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;

namespace Feeding.Services.Persistence;

/// <summary>
/// Minimal Postgres-backed <see cref="IDistributedCache"/> (the L2 store for
/// <c>HybridCache</c>), so .NET 10 persistent-circuit state survives a
/// restart/deploy. Hand-rolled over <see cref="FeedingContext"/> to avoid a
/// third-party Postgres cache package. Uses tracked deletes (not
/// ExecuteDelete) so it also works on the EF InMemory provider in dev/tests.
/// Circuit persistence is infrequent (pause/resume), so per-op EF cost is fine.
/// </summary>
public sealed class PostgresDistributedCache : IDistributedCache
{
    private readonly IDbContextFactory<FeedingContext> _factory;

    public PostgresDistributedCache(IDbContextFactory<FeedingContext> factory) => _factory = factory;

    public byte[]? Get(string key) => GetAsync(key).GetAwaiter().GetResult();

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        using var ctx = _factory.CreateDbContext();
        var now = DateTime.UtcNow;
        var entry = await ctx.DistributedCache.FirstOrDefaultAsync(e => e.Id == key, token);
        if (entry is null) return null;

        if (entry.ExpiresAtUtc <= now)
        {
            ctx.DistributedCache.Remove(entry);
            await ctx.SaveChangesAsync(token);
            return null;
        }

        // Sliding refresh, capped by any absolute expiration.
        if (entry.SlidingTicks is { } ticks)
        {
            var next = now.AddTicks(ticks);
            if (entry.AbsoluteExpirationUtc is { } abs && next > abs) next = abs;
            if (next > entry.ExpiresAtUtc)
            {
                entry.ExpiresAtUtc = next;
                await ctx.SaveChangesAsync(token);
            }
        }

        return entry.Value;
    }

    public void Refresh(string key) => RefreshAsync(key).GetAwaiter().GetResult();

    public Task RefreshAsync(string key, CancellationToken token = default) => GetAsync(key, token);

    public void Remove(string key) => RemoveAsync(key).GetAwaiter().GetResult();

    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        using var ctx = _factory.CreateDbContext();
        var entry = await ctx.DistributedCache.FirstOrDefaultAsync(e => e.Id == key, token);
        if (entry is not null)
        {
            ctx.DistributedCache.Remove(entry);
            await ctx.SaveChangesAsync(token);
        }
    }

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        => SetAsync(key, value, options).GetAwaiter().GetResult();

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        var now = DateTime.UtcNow;
        DateTime? absolute = options.AbsoluteExpiration?.UtcDateTime;
        if (options.AbsoluteExpirationRelativeToNow is { } rel) absolute = now.Add(rel);
        long? slidingTicks = options.SlidingExpiration?.Ticks;

        DateTime expires;
        if (slidingTicks is { } st)
        {
            expires = now.AddTicks(st);
            if (absolute is { } a && a < expires) expires = a;
        }
        else
        {
            // No expiry specified → keep a sane bound rather than forever.
            expires = absolute ?? now.AddHours(4);
        }

        using var ctx = _factory.CreateDbContext();
        var entry = await ctx.DistributedCache.FirstOrDefaultAsync(e => e.Id == key, token);
        if (entry is null)
        {
            ctx.DistributedCache.Add(new DistributedCacheEntry
            {
                Id = key,
                Value = value,
                ExpiresAtUtc = expires,
                AbsoluteExpirationUtc = absolute,
                SlidingTicks = slidingTicks,
            });
        }
        else
        {
            entry.Value = value;
            entry.ExpiresAtUtc = expires;
            entry.AbsoluteExpirationUtc = absolute;
            entry.SlidingTicks = slidingTicks;
        }
        await ctx.SaveChangesAsync(token);
    }
}
