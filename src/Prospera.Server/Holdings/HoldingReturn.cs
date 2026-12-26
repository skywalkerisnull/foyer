namespace Prospera.Server.Holdings;

/// <summary>
/// What one holding did over a period: what it is worth now, plus what it paid and what sales brought, less what it was worth at the start and
/// what was put in since.
/// </summary>
/// <remarks>
/// <para>Over all time the start is nothing and units that came or went without being bought or sold count at what they cost, so the gain is the
/// gain on what is held, plus the gain on what was sold, plus dividends, to the cent. Over any other period they count at what they were worth that
/// day: what they gained before they came isn't this period's, and their cost need not be known.</para>
/// <para>A dividend paid in units is paid out and put straight back, so it is in neither sum. It shows in the units and their worth.</para>
/// </remarks>
/// <param name="StartCents">What it was worth at the end of the day the period starts from.</param>
/// <param name="PutInCents">What was paid for units since, brokerage included.</param>
/// <param name="TakenOutCents">What sales brought in, after brokerage.</param>
/// <param name="PaidOutCents">Dividends in cash.</param>
/// <param name="GainCents">Null when the cost of something isn't known and the period needs it.</param>
internal sealed record HoldingReturn(long StartCents, long EndCents, long PutInCents, long TakenOutCents, long PaidOutCents, long? GainCents)
{
    /// <summary>What was put in and, below zero, taken out, with the day.</summary>
    internal IReadOnlyList<(DateOnly Date, long Cents)> Moved { get; private init; } = [];

    /// <summary>When units were held: from the end of one day to the end of another.</summary>
    internal IReadOnlyList<(int From, int To)> Spans { get; private init; } = [];

    /// <param name="book">The security.</param>
    /// <param name="line">The account's holding of it.</param>
    /// <param name="start">The day whose end the period starts from; null for all time.</param>
    /// <param name="end">The last day.</param>
    public static HoldingReturn Of(SecurityBook book, HoldingLine line, DateOnly? start, DateOnly end)
    {
        checked
        {
            var (from, atStart, worth) = (start ?? line.First.AddDays(-1), start is { } day ? book.WorthOn(line, day) : 0, book.WorthOn(line, end));
            var (putIn, takenOut, paidOut, known) = (0L, 0L, 0L, true);
            var moved = new List<(DateOnly, long)>();
            foreach (var flow in line.Flows.Where(f => f.Date > from && f.Date <= end))
            {
                switch (flow.Kind)
                {
                    case FlowKind.PaidOut:
                        paidOut += flow.Cents!.Value;
                        break;
                    case FlowKind.PutIn or FlowKind.Arrived:
                        if (Amount(flow) is not { } cameIn) known = false;
                        else
                        {
                            putIn += cameIn;
                            moved.Add((flow.Date, cameIn));
                        }

                        break;
                    case FlowKind.TakenOut or FlowKind.Left:
                        if (Amount(flow) is not { } wentOut) known = false;
                        else
                        {
                            takenOut += wentOut;
                            moved.Add((flow.Date, -wentOut));
                        }

                        break;
                }
            }

            return new(atStart, worth, putIn, takenOut, paidOut, known ? worth - atStart - putIn + takenOut + paidOut : null) { Moved = moved, Spans = Held(line, from, end) };
        }

        long? Amount(HoldingFlow flow) => start is null || flow.Kind is FlowKind.PutIn or FlowKind.TakenOut ? flow.Cents
            : book.PriceOn(flow.Date) is { } price ? book.Worth(flow.UnitsE8, price, flow.Date) : flow.Cents;
    }

    private static List<(int, int)> Held(HoldingLine line, DateOnly from, DateOnly end)
    {
        var spans = new List<(int, int)>();
        foreach (var (i, level) in line.Levels.Index())
        {
            if (level.UnitsE8 == 0) continue;
            var (first, last) = (level.Date > from ? level.Date : from, i + 1 < line.Levels.Count && line.Levels[i + 1].Date < end ? line.Levels[i + 1].Date : end);
            if (last > first) spans.Add((first.DayNumber, last.DayNumber));
        }

        return spans;
    }
}

/// <summary>A gain as a part of the money that was at work, for one holding or many together.</summary>
/// <param name="Bp">Basis points; null when no money was at work, or a cost isn't known.</param>
/// <param name="YearlyBp">The yearly rate that compounds to it, once that is over more than a year.</param>
/// <param name="Days">The days with something held.</param>
internal sealed record ReturnRate(int? Bp, int? YearlyBp, int Days)
{
    private const int Year = 365;

    /// <summary>
    /// The gain over the money at work: what there was at the start, plus each amount put in for the part of the period it was there, less each
    /// amount taken out likewise. (This is the modified Dietz method.) Days with nothing held at all count neither as part of the period nor for
    /// any amount, so money that came out and went back in later isn't thought to have been at work between. Dividends in cash are what the money
    /// made, not a part of it taken out. Holdings whose gain isn't known are left out.
    /// </summary>
    public static ReturnRate Of(IEnumerable<HoldingReturn> all)
    {
        checked
        {
            var parts = all.Where(p => p.GainCents is not null).ToList();
            var spans = Join(parts.SelectMany(p => p.Spans));
            var days = spans.Sum(s => s.To - s.From);
            var gain = parts.Aggregate((Int128)0, (sum, p) => sum + p.GainCents!.Value);
            // Cents times days. When no day has passed, each amount put in counts whole, and what came out again that day takes nothing off.
            var worked = parts.Aggregate((Int128)0, (sum, p) => p.Moved.Aggregate(sum + (Int128)p.StartCents * Math.Max(days, 1), (total, m) => total + (days == 0 ? Math.Max(m.Cents, 0) : (Int128)m.Cents * After(m.Date))));
            if (worked <= 0) return new(null, null, days);
            var bp = Whole.Divide(gain * 10_000 * Math.Max(days, 1), worked);
            return bp is < int.MinValue or > int.MaxValue ? new(null, null, days) : new((int)bp, days > Year + 1 ? Yearly(worked + gain * days, worked, days) : null, days);

            int After(DateOnly date) => spans.Sum(s => Math.Max(0, s.To - Math.Max(s.From, date.DayNumber)));
        }
    }

    /// <summary>
    /// The rate that, compounded for a year at a time, grows <paramref name="from"/> to <paramref name="to"/>: the last basis point b for which
    /// (1 + b)^days isn't over (to / from)^365. The powers are compared by their logarithms, so that it stays in whole numbers.
    /// </summary>
    private static int? Yearly(Int128 to, Int128 from, int days)
    {
        if (to <= 0) return -10_000;
        var grown = (Log2(to) - Log2(from)) * Year;
        // From half a basis point below, so that it rounds to the nearest.
        bool Reaches(long bp) => (Log2(20_000 + 2 * bp - 1) - Log2(20_000)) * days <= grown;
        if (Reaches(int.MaxValue)) return null;
        long low = -10_000, high = int.MaxValue;
        while (high - low > 1)
        {
            var middle = (low + high) / 2;
            if (Reaches(middle)) low = middle;
            else high = middle;
        }

        return (int)low;
    }

    /// <summary>The logarithm to base 2, in 2^-60ths, a bit at a time: squaring a number doubles its logarithm.</summary>
    private static Int128 Log2(Int128 value)
    {
        var whole = (int)Int128.Log2(value);
        // Between 1 and 2, in 2^-62ths, so its square still fits.
        var rest = whole > 62 ? (UInt128)value >> (whole - 62) : (UInt128)value << (62 - whole);
        Int128 log = whole;
        for (var bit = 0; bit < 60; bit++)
        {
            rest = (rest * rest) >> 62;
            log <<= 1;
            if (rest >> 63 == 0) continue;
            rest >>= 1;
            log++;
        }

        return log;
    }

    private static List<(int From, int To)> Join(IEnumerable<(int From, int To)> spans)
    {
        var joined = new List<(int From, int To)>();
        foreach (var span in spans.OrderBy(s => s.From))
        {
            if (joined.Count > 0 && span.From <= joined[^1].To) joined[^1] = (joined[^1].From, Math.Max(joined[^1].To, span.To));
            else joined.Add(span);
        }

        return joined;
    }
}
