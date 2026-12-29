namespace Prospera.Server.Forecasts.Signals;

/// <summary>How far off a way of estimating would have been.</summary>
/// <param name="OffCents">The distance between what it said and what came, over all flows and days stood on.</param>
/// <param name="MovedCents">What came, whichever way.</param>
internal readonly record struct Errors(Int128 OffCents, Int128 MovedCents)
{
    /// <summary>As a part of the money that moved, in basis points.</summary>
    public int PartBp => MovedCents == 0 ? 0 : (int)Int128.Min(OffCents * 10_000 / MovedCents, int.MaxValue);

    public static Errors operator +(Errors one, Errors other) => new(one.OffCents + other.OffCents, one.MovedCents + other.MovedCents);
}

/// <summary>
/// Stands at past Mondays, asks for an estimate from what was known then, and holds it against what came in the next 13 weeks. A payment that was only added later counts as known:
/// the records don't say when they were made.
/// </summary>
internal static class Hindsight
{
    public const int WeeksJudged = 13, WeeksToLearn = 13;

    /// <summary>From one day stood on to the next.</summary>
    public const int WeeksApart = 4;

    public const int MostStands = 26;

    /// <summary>How far back anything here looks for what is summed: a year before the first day stood on. What a payment can be like goes back to the first record.</summary>
    public const int WeeksRead = WeeksJudged + (WeeksApart * (MostStands + 1)) + UsualSizes.WeeksOfSizes;

    /// <summary>With fewer nobody can say which way does better.</summary>
    public const int LeastStands = 4;

    /// <summary>
    /// The days to stand on, oldest first. They are the same ones from week to week, each fourth Monday of all there are, so that a choice made by them isn't
    /// another one for being made a week later.
    /// </summary>
    public static IReadOnlyList<DateOnly> Stands(IEnumerable<PaymentFlow> flows)
    {
        var all = flows.ToList();
        if (all.Count == 0) return [];
        var (first, last) = (all.Min(f => f.Since).AddDays(7 * WeeksToLearn), all.Max(f => f.Weeks.To).AddDays(1 - (7 * WeeksJudged)));
        // Day 0 was a Monday.
        last = last.AddDays(-(last.DayNumber % (7 * WeeksApart)));
        var stands = new List<DateOnly>();
        for (var on = last; on >= first && stands.Count < MostStands; on = on.AddDays(-7 * WeeksApart)) stands.Add(on);
        stands.Reverse();
        return stands;
    }

    /// <summary>How far off each way would have been on one day, over the flows that had enough to learn from.</summary>
    public static Errors[] On(DateOnly stand, IReadOnlyList<Known> flows, IReadOnlyList<Estimator> estimators)
    {
        var errors = new Errors[estimators.Count];
        foreach (var flow in flows)
        {
            var ahead = new Weeks(stand, stand.AddDays((7 * WeeksJudged) - 1));
            if (ahead.To >= flow.Before || flow.Flow.Since > stand.AddDays(-7 * WeeksToLearn)) continue;
            var came = flow.In(ahead);
            var fact = came.Aggregate((Int128)0, (sum, p) => sum + p.Cents);
            var moved = came.Aggregate((Int128)0, (sum, p) => sum + Math.Abs(p.Cents));
            var then = flow.On(stand);
            for (var i = 0; i < errors.Length; i++) errors[i] += new Errors(Int128.Abs((estimators[i](then)?.For(WeeksJudged) ?? 0) - fact), moved);
        }

        return errors;
    }
}
