using Prospera.Forecasting;

namespace Prospera.Server.Forecasts.Signals;

/// <summary>
/// How far the money at hand is likely to be from what the averages say, about eight times in ten: by how far they would have been off on the household's own past days, over all its flows together.
/// It is only of what goes by averages: not of recurring items, rates or prices.
/// </summary>
/// <param name="Halves">Half the range's width at each of <see cref="Ahead"/>. Null when the records are too short to say.</param>
internal sealed record Likely(IReadOnlyList<long>? Halves)
{
    /// <summary>How many weeks ahead it was tried. What is between goes in a straight line.</summary>
    public static readonly IReadOnlyList<int> Ahead = [4, 13, 26, 52];

    /// <summary>With less than a year and a half of records, too few past days had time to be wrong.</summary>
    public const int LeastWeeks = 78;

    /// <summary>With fewer past days than this for a time ahead, it goes by a shorter time that has them.</summary>
    private const int LeastStands = 8;

    /// <summary>
    /// How much wider half the range is than the averages were usually off (their root mean square), in hundredths. It isn't a setting, as this is what was measured: with it, what really came was
    /// within the range eight times in ten (the design, section 5).
    /// </summary>
    private const int Wider = 145;

    /// <summary>What is within the range that many days from now, either way.</summary>
    public long Half(int days)
    {
        if (Halves is null || days <= 0) return 0;
        var (from, cents) = (0, 0L);
        for (var i = 0; ; i++)
        {
            var (to, next) = (7 * Ahead[i], Halves[i]);
            // Past the last it goes on as it did: a year's last month ends some days after the 52 weeks.
            if (days <= to || i == Ahead.Count - 1) return cents + Rates.Portion(next - cents, days - from, to - from);
            (from, cents) = (to, next);
        }
    }

    /// <summary>
    /// Stands on past Mondays, four weeks apart, and holds what the way that is used said of the weeks after each against what came. A wrong average stays wrong, so what it is off grows with the time
    /// and not with its root: each time ahead goes by its own misses.
    /// </summary>
    /// <param name="flows">All that is averaged. What an answer said was a one-off is in none of them.</param>
    /// <param name="planned">Spending that goes by envelopes, which are the same in every month.</param>
    /// <param name="ask">What the way that is used said on a day of a flow, and what was known of its months. The second says whether it is of envelopes.</param>
    /// <returns>Null when there is nothing to go by.</returns>
    public static Likely? Of(IReadOnlyList<Known> flows, IReadOnlyList<Known> planned, Func<Known, bool, (Estimate? Said, Season? Season)> ask)
    {
        // Two accounts that only lately had money moved between them don't make the household's records shorter.
        var all = flows.Select(f => (Flow: f, IsPlanned: false)).Concat(planned.Select(f => (Flow: f, IsPlanned: true))).ToList();
        var own = all.Select(f => f.Flow).Where(f => !f.Flow.IsTransfer).ToList();
        if (own.Count == 0) return null;
        // The shortest records decide: a person whose own only began lately would make too few misses.
        var (since, end) = (own.Max(f => f.Flow.Since), own.Min(f => f.Before));
        if (end.DayNumber - since.DayNumber < 7 * LeastWeeks) return new((IReadOnlyList<long>?)null);

        // Not further back than Hindsight stands, as no more is read.
        var (first, oldest) = (since.AddDays(7 * Hindsight.WeeksToLearn), end.AddDays(-7 * (Hindsight.WeeksRead - UsualSizes.WeeksOfSizes)));
        if (oldest > first) first = oldest;
        var missed = Ahead.Select(_ => new List<Int128>()).ToArray();
        var last = end.AddDays(-7 * Ahead[0]);
        for (var on = last.AddDays(-(last.DayNumber % (7 * Hindsight.WeeksApart))); on >= first; on = on.AddDays(-7 * Hindsight.WeeksApart))
        {
            var then = all.Where(f => f.Flow.Flow.AtHand != 0 && f.Flow.Flow.Since <= on.AddDays(-7 * Hindsight.WeeksToLearn)).Select(f => (f.Flow, Then: ask(f.Flow.On(on), f.IsPlanned))).ToList();
            foreach (var (at, weeks) in Ahead.Index())
            {
                var ahead = new Weeks(on, on.AddDays((7 * weeks) - 1));
                if (ahead.To < end) missed[at].Add(then.Aggregate((Int128)0, (sum, f) => sum + (f.Flow.Flow.AtHand * (f.Flow.In(ahead).Aggregate((Int128)0, (came, p) => came + p.Cents) - Said(f.Then.Said, f.Then.Season, ahead)))));
            }
        }

        var (halves, from) = (new List<long>(), 0);
        for (var at = 0; at < Ahead.Count; at++)
        {
            if (missed[at].Count >= LeastStands) from = at;
            var half = Rates.Portion(Rates.Portion(Usually(missed[from]), Wider, 100), Ahead[at], Ahead[from]);
            // Nobody knows more about a later day than about one before it.
            halves.Add(at == 0 ? half : Math.Max(half, halves[^1]));
        }

        return new(halves);

        static long Said(Estimate? said, Season? season, Weeks ahead) =>
            said is null ? 0 : season is null ? said.For(ahead.Count) : Seasons.Of(season.Months, season.YearCents(said.Goes, said.Over.Count), ahead);
    }

    /// <summary>The root mean square, in whole cents.</summary>
    private static long Usually(List<Int128> missed)
    {
        // Far more than any account here can hold, and its squares still fit.
        const long Most = 1_000_000_000_000_000_000;
        var mean = missed.Aggregate((Int128)0, (sum, m) => sum + (Int128.Min(Int128.Abs(m), Most) * Int128.Min(Int128.Abs(m), Most))) / missed.Count;
        Int128 root = Most;
        // Newton's way comes down to it from above.
        while (root * root > mean) root = (root + (mean / root)) / 2;
        return (long)root;
    }
}
