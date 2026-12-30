using Prospera.Server.Imports;
using Prospera.Server.Transactions;

namespace Prospera.Server.Feeds;

/// <summary>A payment on its way, signed as it would be here once it is settled.</summary>
/// <param name="Id">The provider's id as a feed has it here; null when it gave none.</param>
internal sealed record PendingRow(string? Id, DateOnly Date, long Cents, string Words);

/// <summary>A transaction here, of any origin.</summary>
internal sealed record SettledRow(Guid Id, DateOnly Date, long Cents, string MatchText);

/// <summary>Whether what an account comes to with its pending payments can be said, and why not.</summary>
internal enum PendingState
{
    Current,
    /// <summary>The list was read before yesterday. Neither it nor a figure is shown.</summary>
    Old,
    /// <summary>A fetch waits to be looked through: its payments are settled, and not in our balance yet.</summary>
    Waits,
    /// <summary>The settled payments were read after the list, whose newer one couldn't be.</summary>
    Behind,
    /// <summary>Nobody has said yet which way round the bank writes its amounts.</summary>
    WayUnknown,
    /// <summary>The settled payments aren't known to be here whole up to lately.</summary>
    NotWhole,
}

/// <summary>What of a bank's pending payments is shown, and whether they make a second balance. Nothing else goes by it.</summary>
internal static class PendingPlan
{
    /// <summary>
    /// How many days ago a list may have been read, by the day at home. It is read once a day, so until the day's turn yesterday's is the newest there is. One from before that was missed at least once,
    /// and most of what was pending then is settled.
    /// </summary>
    public const int FreshDays = 1;

    /// <summary>How far back the settled payments may stop: over a long weekend a bank posts none.</summary>
    public const int LatelyDays = 4;

    /// <summary>Within how many days a payment is held for the same one. A pending one is dated when it was made, and settles that day or later.</summary>
    public const int NearDays = ImportPlanner.AroundDays;

    /// <param name="readAt">When the list was read, and its day at home.</param>
    /// <param name="newest">The day of the latest pending payment.</param>
    /// <param name="lacksSome">Somebody went on without settled payments that couldn't be read, so our balance lacks them.</param>
    public static PendingState StateOf((DateTimeOffset Time, DateOnly Day) readAt, DateTimeOffset? fetchedAt, DateTimeOffset? settledAt, DateOnly? coveredTo, DateOnly newest, bool waits, bool isWayKnown, bool lacksSome, DateOnly today) =>
        readAt.Day < today.AddDays(-FreshDays) ? PendingState.Old
        : waits ? PendingState.Waits
        : readAt.Time < fetchedAt ? PendingState.Behind
        : !isWayKnown ? PendingState.WayUnknown
        // A pending payment of these days shows as well that the provider isn't answering with what it had weeks ago.
        : lacksSome || fetchedAt is null || settledAt != fetchedAt || coveredTo is null || (coveredTo > newest ? coveredTo : newest) < readAt.Day.AddDays(-LatelyDays) ? PendingState.NotWhole
        : PendingState.Current;

    /// <summary>The days in which a settled payment can be one of the pending ones. Null when there are none: a list can go between two questions of the database.</summary>
    public static (DateOnly From, DateOnly To)? Around(IReadOnlyCollection<DateOnly> days) =>
        days.Count == 0 ? null : (days.Min().AddDays(-NearDays), days.Max().AddDays(NearDays));

    /// <summary>
    /// Leaves out a pending payment only where a settled one here plainly is it: the same id, or the same amount and words on its day or soon after. One that may be the same is shown and counts, with what may
    /// be counted twice. Each settled one answers for one pending one at most.
    /// </summary>
    /// <param name="settled">What is here around those days and is in the account's balance.</param>
    /// <param name="known">The transactions that feeds have an id for.</param>
    /// <param name="isWayKnown">Without it no amount can be held against another.</param>
    public static (IReadOnlyList<PendingRow> Shown, long TwiceCents) Of(IEnumerable<PendingRow> pending, IEnumerable<SettledRow> settled, IReadOnlyDictionary<string, Guid> known, bool isWayKnown)
    {
        var used = new HashSet<Guid>();
        // A note of no money changes nothing.
        var left = pending.Where(p => p.Cents != 0 && !(p.Id is { } id && known.TryGetValue(id, out var same) && used.Add(same))).OrderBy(p => p.Date).ToList();
        if (!isWayKnown) return (Newest(left), 0);

        // Oldest first and each with the earliest that will do: as all look equally many days ahead, no other way pairs more.
        var here = settled.OrderBy(s => s.Date).ThenBy(s => s.Id).ToLookup(s => s.Cents);
        left.RemoveAll(p => Take(p, s => s.Date >= p.Date && s.MatchText == MatchText.From(p.Words)));
        return (Newest(left), left.Where(p => Take(p, s => s.Date >= p.Date.AddDays(-NearDays))).Sum(p => Math.Abs(p.Cents)));

        bool Take(PendingRow p, Func<SettledRow, bool> fits) => here[p.Cents].FirstOrDefault(s => !used.Contains(s.Id) && s.Date <= p.Date.AddDays(NearDays) && fits(s)) is { } same && used.Add(same.Id);
        static IReadOnlyList<PendingRow> Newest(IEnumerable<PendingRow> rows) => [.. rows.Reverse().OrderByDescending(r => r.Date)];
    }
}
