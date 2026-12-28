namespace Prospera.Server.Imports.Parsing;

/// <summary>Finds a file's opening and closing balance from its running balances, whatever order its rows are in.</summary>
internal static class BalanceChain
{
    /// <summary>
    /// Banks date a purchase when it was made and run the balance when it was processed, so on a card neither the first row nor the
    /// earliest date need be where the balances begin. That is the one balance no row leads to, and they end with the one no row goes
    /// on from. A card's debt may be shown as positive, so the balances are tried both ways round. Null unless there is exactly one
    /// answer: then the person is asked, because a wrong opening puts every balance out. So one row alone settles nothing, nor does a
    /// file that ends where it began.
    /// </summary>
    public static (long Opening, long Closing)? Ends(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        if (rows.Count < 2) return null;
        var asShown = Follow(rows, balances);
        var turned = Follow(rows, [.. balances.Select(b => -b)]);
        return asShown is null || turned is null || asShown == turned ? asShown ?? turned : null;
    }

    private static (long Opening, long Closing)? Follow(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        List<long> befores = [], afters = [];
        for (var i = 0; i < rows.Count; i++)
        {
            if (balances[i] is not { } after) return null;
            // Int128, so invented extremes can't overflow.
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
