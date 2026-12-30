using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports;

/// <summary>A transaction that an account holds, with what is told of the import it came from.</summary>
internal sealed record HeldRow(Guid Id, Guid AccountId, Guid? ImportId, DateOnly Date, long AmountCents, bool Sorted, bool Split, bool Noted, bool Linked, bool HasFeedId);

/// <summary>Finds what an import has that its account has twice.</summary>
internal static class Lookalikes
{
    /// <summary>Pairs an import's rows with others of the same amount as near as a file's possible duplicates are, the nearest first, each used once.</summary>
    /// <param name="rows">The import's.</param>
    /// <param name="byAmount">Everything on the account by its amount, in the order of date and id.</param>
    /// <param name="importId">The import.</param>
    /// <param name="similarDays">How far apart two may be.</param>
    /// <param name="work">Counts what it looks at, and stops it.</param>
    public static List<(Guid Row, HeldRow Other)> Find(
        IEnumerable<HeldRow> rows, IReadOnlyDictionary<long, List<HeldRow>> byAmount, Guid importId, int similarDays, LongWork work)
    {
        var paired = new List<(Guid, HeldRow)>();
        var left = rows.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
        // The import's own are left out once and not at every row: a large file can have one amount on one day throughout.
        var others = left.GroupBy(r => r.AmountCents).ToDictionary(g => g.Key, g => new Others(byAmount[g.Key], importId, g.First().Date.DayNumber - similarDays, g.Last().Date.DayNumber + similarDays, work));
        for (var days = 0; days <= similarDays && left.Count > 0; days++)
        {
            left.RemoveAll(row =>
            {
                if (others[row.AmountCents].Take(row, days) is not { } other) return false;
                paired.Add((row.Id, other));
                return true;
            });
        }

        return paired;
    }

    /// <summary>What the rest of the account has of one amount, and which of it no row has yet.</summary>
    private sealed class Others
    {
        private readonly List<HeldRow> rows = [];
        /// <summary>Of all of them, and of those without a feed's id.</summary>
        private readonly Untaken any, withoutId;
        private readonly LongWork work;

        public Others(List<HeldRow> all, Guid importId, int from, int to, LongWork work)
        {
            this.work = work;
            for (var i = FirstFrom(all, from); i < all.Count && all[i].Date.DayNumber <= to; i++)
            {
                work.Step();
                if (all[i].ImportId != importId) rows.Add(all[i]);
            }

            (any, withoutId) = (new(rows.Count), new(rows.Count));
            for (var i = 0; i < rows.Count; i++) if (rows[i].HasFeedId) withoutId.Take(i);
        }

        /// <summary>The earliest that is so near to a row, which is then taken. Two that a feed has an id for each are two: the bank says so.</summary>
        public HeldRow? Take(HeldRow row, int days)
        {
            work.Step();
            if (rows.Count == 0) return null;
            var at = (row.HasFeedId ? withoutId : any).From(FirstFrom(rows, row.Date.DayNumber - days));
            if (at == rows.Count || rows[at].Date.DayNumber > row.Date.DayNumber + days) return null;
            any.Take(at);
            if (!rows[at].HasFeedId) withoutId.Take(at);
            return rows[at];
        }

        /// <summary>The place of the first from a day on.</summary>
        private static int FirstFrom(List<HeldRow> sorted, int day)
        {
            var (low, high) = (0, sorted.Count);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (sorted[middle].Date.DayNumber < day) low = middle + 1;
                else high = middle;
            }

            return low;
        }
    }
}
