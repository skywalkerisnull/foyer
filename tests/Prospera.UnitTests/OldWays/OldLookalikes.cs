using Prospera.Server.Imports;

namespace Prospera.UnitTests.OldWays;

/// <summary>How an import's repeats were found while it compared everything with everything. It is here only to hold the way that replaced it against: both must say the same.</summary>
internal static class OldLookalikes
{
    public static List<(Guid Row, HeldRow Other)> Find(IEnumerable<HeldRow> rows, Dictionary<long, List<HeldRow>> byAmount, Guid importId, int similarDays)
    {
        var used = new HashSet<Guid>();
        var paired = new Dictionary<Guid, HeldRow>();
        var left = rows.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
        for (var days = 0; days <= similarDays; days++)
        {
            foreach (var row in left)
            {
                if (paired.ContainsKey(row.Id)) continue;
                var others = byAmount[row.AmountCents];
                // Sorted by date, so only those within reach are looked at.
                var (low, high) = (0, others.Count);
                while (low < high)
                {
                    var middle = (low + high) / 2;
                    if (others[middle].Date.DayNumber < row.Date.DayNumber - days) low = middle + 1;
                    else high = middle;
                }

                for (var i = low; i < others.Count && others[i].Date.DayNumber <= row.Date.DayNumber + days; i++)
                {
                    var other = others[i];
                    // Two that a feed has an id for each are two: the bank says so.
                    if (other.ImportId == importId || used.Contains(other.Id) || (row.HasFeedId && other.HasFeedId)) continue;
                    used.Add(other.Id);
                    paired.Add(row.Id, other);
                    break;
                }
            }
        }

        return [.. paired.Select(p => (p.Key, p.Value))];
    }
}
