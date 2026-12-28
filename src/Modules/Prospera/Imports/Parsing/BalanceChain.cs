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
    /// The same for a file whose rows aren't in the order its balances run in. Banks date a purchase when it was made and run the
    /// balance when it was processed, so on a card neither the first row nor the earliest date need be where the balances begin. That is
    /// the one balance no row leads to, and they end with the one no row goes on from. Null when a balance is missing or more than one
    /// could be either, as when a row is missing: then the person is asked, because a wrong opening puts every balance out.
    /// </summary>
    public static (long Opening, long Closing)? InAnyOrder(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        List<long> befores = [], afters = [];
        for (var i = 0; i < rows.Count; i++)
        {
            if (balances[i] is not { } after) return null;
            var before = (Int128)after - rows[i].AmountCents;
            if (before < long.MinValue || before > long.MaxValue) return null;
            befores.Add((long)before);
            afters.Add(after);
        }

        return Left(befores, afters) is [var opening] && Left(afters, befores) is [var closing] ? (opening, closing) : null;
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
