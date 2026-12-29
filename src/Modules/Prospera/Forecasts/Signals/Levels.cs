namespace Prospera.Server.Forecasts.Signals;

/// <summary>What makes a change of level, in the numbers that were tried against each other.</summary>
/// <param name="FixedWeeks">Weeks to a total. Null is as few as the flow is paid in nearly every one of: one, two or four.</param>
/// <param name="LeastTotals">How many totals each side has at least.</param>
/// <param name="LeastWeeks">How many weeks the new level has lasted at least, unless its totals are all but equal, as a rent's or a pay's are.</param>
/// <param name="LeastSpreads">How many spreads the two sides differ by at least, for as many totals as there are. Null is without this.</param>
/// <param name="LeastFallPercent">How much of the distance from the middle it must take away.</param>
/// <param name="LeastPartPercent">How much the levels differ by at least, as a part of the larger.</param>
/// <param name="SeesQuiet">Whether a flow that had payments and then none for a long time is over.</param>
internal sealed record LevelRule(int? FixedWeeks, int LeastTotals, int LeastWeeks, int? LeastSpreads, int LeastFallPercent, int LeastPartPercent, bool SeesQuiet)
{
    /// <summary>As the design had it at first.</summary>
    public static readonly LevelRule Designed = new(4, 3, 12, null, 33, 25, false);

    public static readonly LevelRule Settled = new(null, 4, 9, 8, 0, 10, true);
}

/// <summary>
/// Finds the last time that what a flow comes to changed for good. It goes by the flow's total, since what replaces something can have other words and be paid from another account.
/// </summary>
internal static class Levels
{
    /// <summary>How far back it looks.</summary>
    public const int WeeksBack = 52;

    /// <summary>A smaller change isn't worth telling: $25 a week, and a quarter.</summary>
    private const long LeastWeeklyCents = 25_00;

    private const int Times = 2;

    /// <summary>How long a flow must have had nothing to be over, at least: longer than a holiday.</summary>
    private const int DaysQuiet = 42;

    /// <returns>The Monday from which the new level goes, or null.</returns>
    public static DateOnly? Changed(Known known, LevelRule rule)
    {
        if (known.Last(WeeksBack) is not { } weeks) return null;
        var payments = known.In(weeks);
        if (payments.Count == 0) return null;
        if (rule.SeesQuiet && IsOver(payments, weeks) && known.GoTo(weeks.To, payments)) return payments[^1].On.AddDays(7 - (payments[^1].On.DayNumber % 7));
        // A week's money, latest last. One that is a refund makes it less.
        var weekly = new long[weeks.Count];
        var paid = new bool[weeks.Count];
        foreach (var p in payments)
        {
            var week = (p.On.DayNumber - weeks.From.DayNumber) / 7;
            weekly[week] += known.Flow.MoneyOut ? -p.Cents : p.Cents;
            paid[week] = true;
        }

        if ((rule.FixedWeeks ?? Often(paid)) is not { } each) return null;
        // They end where the weeks do, so what is too little for a total is at the far end.
        var totals = new long[weeks.Count / each];
        for (var i = 0; i < totals.Length * each; i++) totals[^((i / each) + 1)] += weekly[^(i + 1)];
        var from = 0;
        for (var time = 0; time < Times && Split(totals.AsSpan(from), each, rule) is { } split; time++)
        {
            // Less may only be a file that wasn't imported yet.
            if (split.IsLess && !known.GoTo(weeks.To, payments)) break;
            from += split.At;
        }

        return from == 0 ? null : weeks.To.AddDays(1 - (7 * each * (totals.Length - from)));
    }

    /// <summary>Whether there were four payments or more, and then none for twice as long as they were ever apart. A few weeks of something never make a level that a split could show.</summary>
    private static bool IsOver(ArraySegment<Payment> payments, Weeks weeks)
    {
        var quiet = weeks.To.DayNumber - payments[^1].On.DayNumber;
        if (payments.Count < 4 || quiet < DaysQuiet) return false;
        for (var i = 1; i < payments.Count; i++)
        {
            if ((payments[i].On.DayNumber - payments[i - 1].On.DayNumber) * 2 > quiet) return false;
        }

        return true;
    }

    /// <summary>The fewest weeks that nearly always have a payment, between the first and the last there is. One paid less often than each four weeks has no level to change.</summary>
    private static int? Often(bool[] paid)
    {
        var (first, last) = (Array.IndexOf(paid, true), Array.LastIndexOf(paid, true));
        foreach (var each in new[] { 1, 2, 4 })
        {
            var (with, of) = (0, 0);
            for (var at = first; at + each - 1 <= last; at += each, of++) with += Array.IndexOf(paid, true, at, each) >= 0 ? 1 : 0;
            if (of >= 3 && with * 10 >= of * 9) return each;
        }

        return null;
    }

    /// <summary>Where the totals are best cut in two, if that is a change.</summary>
    private static (int At, bool IsLess)? Split(ReadOnlySpan<long> totals, int each, LevelRule rule)
    {
        var (n, least) = (totals.Length, rule.LeastTotals);
        if (n < 2 * least) return null;
        var (best, fewest) = (0, Int128.MaxValue);
        Span<Int128> before = stackalloc Int128[n + 1];
        Span<long> sorted = stackalloc long[n];
        for (var i = 0; i < n; i++) before[i + 1] = Put(sorted[..(i + 1)], totals[i]);
        for (var i = n - 1; i >= least; i--)
        {
            var after = Put(sorted[..(n - i)], totals[i]);
            if (n - i < least || before[i] + after >= fewest) continue;
            (best, fewest) = (i, before[i] + after);
        }

        if (best == 0 || fewest * 100 > before[n] * (100 - rule.LeastFallPercent)) return null;
        var (old, now) = (MiddleOf(totals[..best]), MiddleOf(totals[best..]));
        var apart = Int128.Abs((Int128)now - old);
        if (apart < LeastWeeklyCents * each || apart * 100 < Int128.Max(Int128.Abs(old), Int128.Abs(now)) * rule.LeastPartPercent) return null;
        var isLess = now < old;
        if (rule.LeastSpreads is not { } spreads) return (best, isLess);

        var level = Int128.Max(Int128.Abs(old), Int128.Abs(now));
        // Where all is as good as equal on both sides, as a rent's or a pay's payments are, there is no noise that it could be.
        if (IsEven(totals[..best], old, level, 75) && IsEven(totals[best..], now, level, 100)) return (best, isLess);
        // One dear month isn't a change.
        if ((n - best) * each < rule.LeastWeeks) return null;
        for (var i = 0; i < n; i++) sorted[i] = Math.Abs(totals[i] - (i < best ? old : now));
        sorted.Sort();
        // At least a twentieth of the level, or equal payments would make any change plain.
        var spread = Int128.Max((Int128)UsualSizes.Middle(sorted) * 14_826 / 10_000, level / 20);
        // How far the middles of two sides differ by chance goes down with how many each has: apart / spread ≥ spreads × √(1/one + 1/other), without the root.
        return apart * apart * best * (n - best) >= spread * spread * spreads * spreads * n ? (best, isLess) : null;
    }

    /// <summary>Whether at least so many percent are within a twentieth of the level from the middle.</summary>
    private static bool IsEven(ReadOnlySpan<long> some, long middle, Int128 level, int percent)
    {
        var even = 0;
        foreach (var one in some) even += Int128.Abs((Int128)one - middle) * 20 <= level ? 1 : 0;
        return even * 100 >= some.Length * percent;
    }

    /// <summary>Puts one more among those in order, in the last place, and gives their distance from the middle.</summary>
    private static Int128 Put(Span<long> sorted, long one)
    {
        var at = sorted.Length - 1;
        for (; at > 0 && sorted[at - 1] > one; at--) sorted[at] = sorted[at - 1];
        sorted[at] = one;
        Int128 distance = 0;
        for (var i = 0; i < sorted.Length / 2; i++) distance += (Int128)sorted[^(i + 1)] - sorted[i];
        return distance;
    }

    private static long MiddleOf(ReadOnlySpan<long> some)
    {
        Span<long> sorted = stackalloc long[some.Length];
        some.CopyTo(sorted);
        sorted.Sort();
        return UsualSizes.Middle(sorted);
    }
}
