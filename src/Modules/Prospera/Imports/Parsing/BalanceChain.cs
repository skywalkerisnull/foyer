namespace Prospera.Server.Imports.Parsing;

/// <summary>Finds a file's opening and closing balance from its running balances, whichever way round the file is.</summary>
internal static class BalanceChain
{
    /// <summary>Null when any balance is missing, they follow in neither order, or they follow in both with different answers.</summary>
    public static (long Opening, long Closing)? Ends(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        if (rows.Count == 0) return null;
        var oldestFirst = Follow(rows, balances, 0, 1);
        var newestFirst = Follow(rows, balances, rows.Count - 1, -1);
        if (oldestFirst is null || newestFirst is null || oldestFirst == newestFirst) return oldestFirst ?? newestFirst;
        return rows[0].Date.CompareTo(rows[^1].Date) switch
        {
            < 0 => oldestFirst,
            > 0 => newestFirst,
            _ => null,
        };
    }

    private static (long Opening, long Closing)? Follow(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances, int first, int step)
    {
        long? opening = null;
        long running = 0;
        for (var i = first; i >= 0 && i < rows.Count; i += step)
        {
            if (balances[i] is not { } balance) return null;
            // Int128, so invented extremes can't overflow.
            var before = (Int128)balance - rows[i].AmountCents;
            if (before < long.MinValue || before > long.MaxValue || (opening is not null && before != running)) return null;
            opening ??= (long)before;
            running = balance;
        }

        return opening is { } o ? (o, running) : null;
    }

    /// <summary>
    /// The same for a file whose balances don't follow from the first row to the last: a row that couldn't be read is missing between
    /// two others, or a day's rows are in no order. Each end is worked out by itself, from the balances of its own day, so a gap
    /// further in changes neither. Null at an end that stays unsettled, and at both unless more than half of the rows follow another.
    /// </summary>
    public static (long? Opening, long? Closing) EachEnd(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        var known = new List<(DateOnly Date, long Before, long After)>(rows.Count);
        var unknown = new HashSet<DateOnly>();
        for (var i = 0; i < rows.Count; i++)
        {
            var before = (Int128)(balances[i] ?? 0) - rows[i].AmountCents;
            if (balances[i] is { } after && before >= long.MinValue && before <= long.MaxValue) known.Add((rows[i].Date, (long)before, after));
            else unknown.Add(rows[i].Date);
        }

        var following = known.Count - Left(known.Select(k => k.After), known.Select(k => k.Before)).Count;
        if (following * 2 <= rows.Count - 1) return default;
        var days = known.GroupBy(k => k.Date).OrderBy(d => d.Key).ToList();
        return (unknown.Any(d => d <= days[0].Key) ? null : End(days, true), unknown.Any(d => d >= days[^1].Key) ? null : End(days.AsEnumerable().Reverse(), false));
    }

    /// <summary>The balance the first of these days begins with, or the last one ends with: the one that no other row of the day leads to or on from.</summary>
    private static long? End(IEnumerable<IGrouping<DateOnly, (DateOnly Date, long Before, long After)>> days, bool opening)
    {
        List<HashSet<long>> flat = [];
        foreach (var day in days)
        {
            var (befores, afters) = (day.Select(k => k.Before).ToList(), day.Select(k => k.After).ToList());
            var left = opening ? Left(befores, afters) : Left(afters, befores);
            if (left.Count > 0) return left.Count == 1 && flat.TrueForAll(f => f.Contains(left[0])) ? left[0] : null;
            flat.Add([.. afters]); // it came back to where it began, which the day beside it says
        }

        return null;
    }

    /// <summary>The first amounts less the second, each as often as it is there.</summary>
    private static List<long> Left(IEnumerable<long> from, IEnumerable<long> less)
    {
        var counts = less.CountBy(c => c).ToDictionary();
        var left = new List<long>();
        foreach (var cents in from)
        {
            if (counts.GetValueOrDefault(cents) > 0) counts[cents]--;
            else left.Add(cents);
        }

        return left;
    }
}
