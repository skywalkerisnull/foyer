namespace Prospera.Server.Forecasts.Signals;

/// <summary>How far above the usual a payment must be to be unusual, in tenths of a spread.</summary>
internal enum Caution { OnlyWhatIsPlain = 40, Usual = 30, More = 25 }

/// <summary>
/// Which payments of a flow are far bigger than it usually has, and like nothing before. The fixed limits of <see cref="RecentPayments"/> miss the $900 that is far more
/// than the rest of a small flow. The middle and the spread around it don't move for one payment, as an average does.
/// </summary>
internal static class UsualSizes
{
    /// <summary>With fewer, nobody can say what is usual.</summary>
    public const int LeastPayments = 8;

    /// <summary>What is usual goes by a year, so that it isn't what the last few weeks happened to be.</summary>
    public const int WeeksOfSizes = 52;

    /// <summary>Records of two quarters, or a quarterly bill would be a one-off.</summary>
    public const int LeastWeeks = 26;

    /// <summary>Payments nearer than this are one, paid in parts. As in <see cref="RecentPayments"/>.</summary>
    public const int DaysApart = 6;

    /// <summary>One worth less than this many weeks of its flow for each three spreads makes little difference to it. In flows with many payments this decides, so the caution goes for it too.</summary>
    private const int LeastWeeksWorth = 2;

    /// <summary>Those in the weeks that aren't likely to come again.</summary>
    public static IReadOnlyList<Payment> Unusual(Known known, Weeks weeks, Caution caution)
    {
        if (known.Last(WeeksOfSizes) is not { } year || year.Count < LeastWeeks) return [];
        var some = known.In(year);
        var (total, count) = ((Int128)0, 0);
        foreach (var p in some)
        {
            if (p.Cents < 0 == known.Flow.MoneyOut) (total, count) = (total + Math.Abs(p.Cents), count + 1);
        }

        if (count < LeastPayments) return [];
        // Few are large enough to matter, and often none is, so what is usual is only worked out for those.
        var large = known.In(weeks).Where(IsLarge).ToList();
        if (large.Count == 0) return [];
        var sizes = some.Where(p => p.Cents < 0 == known.Flow.MoneyOut).Select(p => Math.Abs(p.Cents)).Order().ToArray();
        var middle = Middle(sizes);
        var spread = Spread(sizes, middle);
        // Ten-thousandths of a cent, for the 1.4826 that makes the spread of ordinary payments what is usually called one.
        var limit = ((Int128)middle * 10_000) + (Int128.Max((Int128)spread * 14_826, (Int128)middle * 2_500) * (int)caution / 10);
        return [.. large.Where(p => (Int128)Math.Abs(p.Cents) * 10_000 > limit && !known.HasLike(p) && !RecentPayments.IsSeveralAtOnce(p, known.Ever, known.Before, known.Flow.IsTransfer))];

        bool IsLarge(Payment p)
        {
            // What a transfer paid back is taken off it, whatever it comes to.
            if (known.Flow.IsTransfer && p.Cents < 0) return false;
            var size = Math.Abs(p.Cents);
            // A refund isn't among the sizes, so what it is worth is held against all of them.
            var rest = total - (p.Cents < 0 == known.Flow.MoneyOut ? size : 0);
            return size >= RecentPayments.LeastToSpreadCents && (Int128)size * year.Count * (int)Caution.Usual >= rest * LeastWeeksWorth * (int)caution;
        }
    }

    /// <summary>The middle one, or halfway between the two there are.</summary>
    public static long Middle(ReadOnlySpan<long> sorted) => sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (long)(((Int128)sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2);

    /// <summary>The middle distance from the middle.</summary>
    private static long Spread(long[] sizes, long middle)
    {
        var apart = Array.ConvertAll(sizes, s => Math.Abs(s - middle));
        Array.Sort(apart);
        return Middle(apart);
    }
}
