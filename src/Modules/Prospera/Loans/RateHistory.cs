namespace Prospera.Server.Loans;

/// <summary>A rate from a date, as the bank's notes have it.</summary>
/// <param name="RateBp">The lowest when it is <paramref name="IsUndecided"/>.</param>
/// <param name="Others">What other notes gave for the same date. The one whose row has the latest date holds.</param>
/// <param name="ByThen">It was only confirmed on that date, so it may have begun earlier.</param>
/// <param name="IsUndecided">The rows that disagree are from one day, so nothing says which came last: the order of a file's rows isn't kept.</param>
internal sealed record NotedStep(DateOnly From, int RateBp, IReadOnlyList<int> Others, bool ByThen, bool IsUndecided)
{
    /// <summary>Each that may hold from then: only one, unless it is undecided.</summary>
    public IReadOnlyList<int> Rates => IsUndecided ? [RateBp, .. Others] : [RateBp];

    /// <summary>Whether the bank may charge this rate from then.</summary>
    public bool Allows(int rateBp) => Rates.Contains(rateBp);
}

/// <summary>A loan's rates over time, worked out from its bank's notes.</summary>
internal static class RateHistory
{
    /// <summary>
    /// The changes in date order, without one that gives the rate there was already. A confirmation counts only before the first
    /// change. After that it is passed over even when it disagrees: it doesn't say when another rate began.
    /// </summary>
    /// <param name="notes">In any order.</param>
    public static IReadOnlyList<NotedStep> Of(IEnumerable<RateNote> notes)
    {
        var all = notes.ToList();
        var firstChange = all.Where(n => !n.Confirms).Select(n => (DateOnly?)n.From).Min();
        var steps = new List<NotedStep>();
        foreach (var day in all.Where(n => !n.Confirms || firstChange is null || n.From < firstChange).GroupBy(n => n.From).OrderBy(g => g.Key))
        {
            var latest = day.Max(n => n.RowDate);
            var last = day.Where(n => n.RowDate == latest).Select(n => n.RateBp).Distinct().Order().ToList();
            var others = (last.Count > 1 ? last : [.. day.Select(n => n.RateBp).Distinct().Order()]).Where(bp => bp != last[0]).ToList();
            // Two notes that disagree are said even where the one that holds changes nothing.
            if (steps.Count > 0 && steps[^1] is { IsUndecided: false } before && before.RateBp == last[0] && others.Count == 0) continue;
            steps.Add(new(day.Key, last[0], others, day.First().Confirms, last.Count > 1));
        }

        return steps;
    }
}
