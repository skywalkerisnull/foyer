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
        var turn = (await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.SqlQuery<DateTimeOffset>(
            $"""
            INSERT INTO feed_paces (limited_by, next_call_at) VALUES ({limitedBy}, {now + between})
            ON CONFLICT (limited_by) DO UPDATE SET next_call_at = GREATEST(feed_paces.next_call_at, {now}) + {between}
            RETURNING next_call_at AS "Value"
            """).ToListAsync(ct))[0] - between;
        if (Wait(turn - now) is var wait && wait > TimeSpan.Zero) await Task.Delay(wait, clock, ct);
    }

    /// <summary>How long to wait here for a turn. One that is further off is come back for, since every other connection waits meanwhile.</summary>
    internal static TimeSpan Wait(TimeSpan until) => until > Longest ? throw new FeedException(FeedTrouble.TryLater, until) : until;

    public async Task HoldAsync(TimeSpan time, CancellationToken ct)
    {
        var until = clock.GetUtcNow() + time;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProsperaDbContext>().Database.ExecuteSqlAsync(
            $"""
            INSERT INTO feed_paces (limited_by, next_call_at) VALUES ({limitedBy}, {until})
            ON CONFLICT (limited_by) DO UPDATE SET next_call_at = GREATEST(feed_paces.next_call_at, EXCLUDED.next_call_at)
            """, ct);
    }
}
