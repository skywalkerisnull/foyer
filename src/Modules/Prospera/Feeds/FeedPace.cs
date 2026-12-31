using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Server.Data;

namespace Prospera.Server.Feeds;

/// <summary>
/// A provider's pace, kept in the database: each call takes the next turn there before it is made. So several servers share it, and one that has just started doesn't begin again. Turns that were
/// taken and not used, by a server that stopped, only cost time.
/// </summary>
/// <param name="limitedBy">What the limit is counted by, as a print (<see cref="FeedIds.Print"/>).</param>
internal sealed class FeedPace(IServiceScopeFactory scopes, TimeProvider clock, string limitedBy, TimeSpan between) : IFeedPace
{
    /// <summary>The longest a turn, or a limit that is over soon, is waited for on the spot.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(90);

    public async Task TurnAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        DateTimeOffset turn;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Held from reading when the next call may be until this one is counted, so no two have the same turn.
            await db.InsertMissingAsync(new FeedPaceEntity { LimitedBy = limitedBy, NextCallAt = now }, ct);
            var next = await db.FeedPaces.Where(p => p.LimitedBy == limitedBy).ForUpdate().Select(p => p.NextCallAt).SingleAsync(ct);
            turn = next > now ? next : now;
            await db.FeedPaces.Where(p => p.LimitedBy == limitedBy).ExecuteUpdateAsync(set => set.SetProperty(p => p.NextCallAt, turn + between), ct);
            await transaction.CommitAsync(ct);
        }

        if (Wait(turn - now) is var wait && wait > TimeSpan.Zero) await Task.Delay(wait, clock, ct);
    }

    /// <summary>How long to wait here for a turn. One that is further off is come back for, since every other connection waits meanwhile.</summary>
    internal static TimeSpan Wait(TimeSpan until) => until > Longest ? throw new FeedException(FeedTrouble.TryLater, until) : until;

    public async Task HoldAsync(TimeSpan time, CancellationToken ct)
    {
        var until = clock.GetUtcNow() + time;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
        // Only ever later.
        if (await db.InsertMissingAsync(new FeedPaceEntity { LimitedBy = limitedBy, NextCallAt = until }, ct) == 0)
        {
            await db.FeedPaces.Where(p => p.LimitedBy == limitedBy && p.NextCallAt < until).ExecuteUpdateAsync(set => set.SetProperty(p => p.NextCallAt, until), ct);
        }
    }
}
