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
    /// The same for a file whose rows aren't in the order its balances run in, or that has a row missing. Banks date a purchase when
    /// it was made and run the balance when it was processed, so on a card neither the first row nor the earliest date need be where
    /// the balances begin. That is the balance no row leads to, and they end with the one no row goes on from. With a row missing
    /// there are more of those, and the one at the earliest or latest date counts. Null at an end that stays unsettled, and at both
    /// unless more than half of the rows follow another.
    /// </summary>
    public static (long? Opening, long? Closing) EachEnd(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        var known = new List<(DateOnly Date, long Before, long After)>(rows.Count);
        var unknown = new List<DateOnly>();
        for (var i = 0; i < rows.Count; i++)
        {
            var before = (Int128)(balances[i] ?? 0) - rows[i].AmountCents;
            if (balances[i] is { } after && before >= long.MinValue && before <= long.MaxValue) known.Add((rows[i].Date, (long)before, after));
            else unknown.Add(rows[i].Date);
        }

        var ends = Left(known.Select(k => k.After), known.Select(k => k.Before));
        if ((known.Count - ends.Count) * 2 <= rows.Count - 1) return default;
        var begins = Left(known.Select(k => k.Before), known.Select(k => k.After));
        // Days counted backwards make the latest the first.
        var opening = First(begins, [.. known.Select(k => (k.Date.DayNumber, k.Before, k.After))]);
        var closing = First(ends, [.. known.Select(k => (-k.Date.DayNumber, k.After, k.Before))]);
        return (opening is { } o && !unknown.Exists(d => d.DayNumber <= o.Day) ? o.Cents : null, closing is { } c && !unknown.Exists(d => -d.DayNumber <= c.Day) ? c.Cents : null);
    }

    /// <summary>The one of these balances that is on the first day; of two on one day, the one that nothing else that day meets.</summary>
    private static (int Day, long Cents)? First(List<long> open, List<(int Day, long Cents, long Other)> rows)
    {
        if (open.Count == 0) return null;
        var dated = open.Distinct().Select(cents => (Day: rows.Where(r => r.Cents == cents).Min(r => r.Day), Cents: cents)).ToList();
        var day = dated.Min(d => d.Day);
        dated.RemoveAll(d => d.Day != day);
        if (dated.Count > 1) dated.RemoveAll(d => rows.Exists(r => r.Day == day && r.Other == d.Cents));
        return dated.Count == 1 ? dated[0] : null;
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
