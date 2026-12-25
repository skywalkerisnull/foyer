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
}
