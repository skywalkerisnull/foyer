using System.Collections.Concurrent;
using Feeding.Data;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>One at a time, across servers, for what's looked at and then written: two at the same moment would each find nothing in the way.</summary>
internal sealed class Turns(IDbContextFactory<FeedingContext> contexts)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> here = new();

    public async Task<T> TakeAsync<T>(string what, Func<Task<T>> act, CancellationToken ct)
    {
        // Here first, so those waiting don't each hold a connection the one whose turn it is needs.
        var mine = here.GetOrAdd(what, _ => new(1, 1));
        await mine.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await using var turn = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({"feeding." + what}))", ct);
            var done = await act();
            await turn.CommitAsync(ct);
            return done;
        }
        finally
        {
            mine.Release();
        }
    }
}
