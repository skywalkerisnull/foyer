namespace Prospera.Server.Imports.Parsing;

/// <summary>Finds a file's opening and closing balance from its running balances, whatever order its rows are in.</summary>
internal static class BalanceChain
{
    /// <summary>
    /// Banks date a purchase when it was made and run the balance when it was processed, so on a card neither the first row nor the
    /// earliest date need be where the balances begin. That is the one balance no row leads to, and they end with the one no row goes
    /// on from. A card's debt may be shown as positive, so the balances are tried both ways round. Null unless there is exactly one
    /// answer: then the person is asked, because a wrong opening puts every balance out. So one row alone settles nothing, nor does a
    /// file that ends where it began. Rows all of one amount join up both ways round, once forwards and once backwards: then the dates
    /// say which, when they are too far apart for the bank to have been slow with one.
    /// </summary>
    public static (long Opening, long Closing)? Ends(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances)
    {
        if (rows.Count < 2) return null;
        var asShown = Follow(rows, balances);
        var turned = Follow(rows, [.. balances.Select(b => -b)]);
        if (asShown is null || turned is null || asShown == turned) return asShown ?? turned;
        var backwards = balances.Select(b => -b).ToList();
        return (Runs(rows, balances, asShown.Value), Runs(rows, backwards, turned.Value)) switch
        {
            ( > 0, < 0) => asShown,
            ( < 0, > 0) => turned,
            _ => null,
        };
    }

    /// <summary>The most days between when a purchase is made and when the bank processes it: refunds and purchases overseas are the slowest.</summary>
    private const int SlowestDays = 14;

    /// <summary>1 when the opening is clearly before the closing by date, -1 when it is clearly after, and 0 when it can't be said.</summary>
    private static int Runs(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances, (long Opening, long Closing) ends)
    {
        var begins = rows.Where((r, i) => (Int128)balances[i]!.Value - r.AmountCents == ends.Opening).Select(r => r.Date).ToList();
        var stops = rows.Where((_, i) => balances[i] == ends.Closing).Select(r => r.Date).ToList();
        return stops.Min().DayNumber - begins.Max().DayNumber > SlowestDays ? 1 : begins.Min().DayNumber - stops.Max().DayNumber > SlowestDays ? -1 : 0;
    }

    /// <summary>The same for a file with one row, its balance the way round that the amounts are. Nothing in the file bears it out.</summary>
    public static (long Opening, long Closing)? OfOne(IReadOnlyList<ParsedRow> rows, IReadOnlyList<long?> balances, bool flipped)
    {
        if (rows.Count != 1 || (flipped ? -balances[0] : balances[0]) is not { } after) return null;
        var before = (Int128)after - rows[0].AmountCents;
        return before < long.MinValue || before > long.MaxValue ? null : ((long)before, after);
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
