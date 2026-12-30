using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports;

/// <summary>
/// The other ways that rows of one amount can be paired with the account's transactions of that amount, each with one of its own. Rows of one day fit the same transactions, so once one of them has been
/// looked at, the others that are paired find nothing more: only the first of each day counts, however many there are.
/// </summary>
internal sealed class OtherWays
{
    /// <summary>The transactions of one day that have a bank's id, or that have none; by their places among all of them.</summary>
    private sealed class Day
    {
        public SortedSet<int> Free { get; } = [];
        /// <summary>Those that rows have, by the rows' day and whether those have an id.</summary>
        public Dictionary<(int Day, bool HasId), SortedSet<int>> Taken { get; } = [];
        /// <summary>The last search that came past, and whether one found that nothing can be moved from here.</summary>
        public int SeenBy { get; set; }
        public bool IsClosed { get; set; }
    }

    private readonly PlannedRow[] plan;
    private readonly IReadOnlyList<ExistingRow> all;
    private readonly Dictionary<Guid, int> places;
    private readonly int?[] rowOf;
    private readonly Dictionary<(int Day, bool HasId), Day> days = [];
    private readonly int similarDays;
    private readonly LongWork work;
    private int left, searches;

    /// <param name="plan">The rows, which are paired in place.</param>
    /// <param name="all">The transactions.</param>
    /// <param name="taken">The row that each of those has that has one.</param>
    /// <param name="similarDays">How far apart the two may be.</param>
    /// <param name="work">Counts what it looks at, and stops it.</param>
    public OtherWays(PlannedRow[] plan, IReadOnlyList<ExistingRow> all, IReadOnlyDictionary<Guid, int> taken, int similarDays, LongWork work)
    {
        (this.plan, this.all, this.similarDays, this.work) = (plan, all, similarDays, work);
        (places, rowOf) = (new(all.Count), new int?[all.Count]);
        for (var i = 0; i < all.Count; i++)
        {
            work.Step();
            places[all[i].Id] = i;
            var key = (all[i].Date.DayNumber, all[i].BankId is not null);
            if (!days.TryGetValue(key, out var day)) days[key] = day = new();
            if (taken.TryGetValue(all[i].Id, out var row)) Give(i, row);
            else
            {
                day.Free.Add(i);
                left++;
            }
        }
    }

    /// <summary>
    /// Pairs a row by the shortest way from it to a transaction that nothing accounts for, over rows that could have been paired another way: the nearest dates first, then the transactions' order.
    /// Nothing changes when there is none.
    /// </summary>
    public void Pair(int row)
    {
        if (left == 0) return;
        searches++;
        // For a transaction, the row it was come to from. For the days of rows that were come to, that they were.
        var from = new Dictionary<int, int>();
        var (reached, next, seen) = (new HashSet<(int, bool)> { KindOf(row) }, new Queue<int>([row]), new List<Day>());
        int? free = null;
        while (free is null && next.TryDequeue(out var at))
        {
            for (var apart = 0; apart <= similarDays && free is null; apart++)
            {
                var near = Near(at, apart);
                free = near.Where(d => d.Free.Count > 0).Select(d => (int?)d.Free.Min).Min();
                var moving = new List<(int Place, (int, bool) Kind)>();
                foreach (var day in near)
                {
                    foreach (var (kind, those) in day.Taken)
                    {
                        work.Step();
                        if (!reached.Contains(kind) && !(those.Min > free)) moving.Add((those.Min, kind));
                    }

                    day.SeenBy = searches;
                    seen.Add(day);
                }

                foreach (var (place, kind) in moving.OrderBy(m => m.Place))
                {
                    if (!reached.Add(kind)) continue;
                    from[place] = at;
                    next.Enqueue(rowOf[place]!.Value);
                }

                if (free is { } found) from[found] = at;
            }
        }

        if (free is null)
        {
            // Every row that has one of these fits only these, so no later search gets any further from here.
            foreach (var day in seen) day.IsClosed = true;
            return;
        }

        left--;
        for (var to = free; to is { } place;)
        {
            var at = from[place];
            var before = plan[at].Recognised ?? plan[at].SimilarTo;
            var isFar = Math.Abs(all[place].Date.DayNumber - plan[at].Row.Date.DayNumber) > ImportPlanner.AroundDays;
            plan[at] = plan[at].State == RowState.AlreadyImported ? plan[at] with { Recognised = all[place].Id } : plan[at] with { State = RowState.PossibleDuplicate, SimilarTo = all[place].Id, IsFar = isFar };
            Give(place, at);
            to = before is { } id ? places[id] : null;
        }
    }

    private (int Day, bool HasId) KindOf(int row) => (plan[row].Row.Date.DayNumber, plan[row].Row.BankId is not null);

    private Day DayOf(int place) => days[(all[place].Date.DayNumber, all[place].BankId is not null)];

    /// <summary>The days exactly so far from a row that it could be on and this search hasn't seen. The bank gave each of two with an id its own.</summary>
    private List<Day> Near(int row, int apart)
    {
        var (on, hasId) = KindOf(row);
        var near = new List<Day>(4);
        foreach (var day in apart == 0 ? [on] : new[] { on - apart, on + apart })
        {
            foreach (var withId in hasId ? [false] : new[] { false, true })
            {
                work.Step();
                if (days.TryGetValue((day, withId), out var found) && !found.IsClosed && found.SeenBy != searches) near.Add(found);
            }
        }

        return near;
    }

    private void Give(int place, int row)
    {
        var day = DayOf(place);
        day.Free.Remove(place);
        if (rowOf[place] is { } had)
        {
            var those = day.Taken[KindOf(had)];
            those.Remove(place);
            if (those.Count == 0) day.Taken.Remove(KindOf(had));
        }

        rowOf[place] = row;
        if (!day.Taken.TryGetValue(KindOf(row), out var its)) day.Taken[KindOf(row)] = its = [];
        its.Add(place);
    }
}
