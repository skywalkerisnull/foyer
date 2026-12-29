namespace Prospera.Server.Loans;

/// <summary>A rate from a date, as the bank's notes have it.</summary>
/// <param name="Others">What other notes gave for the same date. The one whose row came last holds.</param>
/// <param name="ByThen">It was only confirmed on that date, so it may have begun earlier.</param>
internal sealed record NotedStep(DateOnly From, int RateBp, IReadOnlyList<int> Others, bool ByThen);

/// <summary>A loan's rates over time, worked out from its bank's notes.</summary>
internal static class RateHistory
{
    /// <summary>
    /// The changes in date order, without one that gives the rate there was already. A confirmation counts only before the first
    /// change. After that it is passed over even when it disagrees: it doesn't say when another rate began.
    /// </summary>
    /// <param name="notes">In the order of their rows: of two rows from one day, the later in the list is the later one.</param>
    public static IReadOnlyList<NotedStep> Of(IEnumerable<RateNote> notes)
    {
        var all = notes.ToList();
        var firstChange = all.Where(n => !n.Confirms).Select(n => (DateOnly?)n.From).Min();
        var steps = new List<NotedStep>();
        foreach (var day in all.Where(n => !n.Confirms || firstChange is null || n.From < firstChange).GroupBy(n => n.From).OrderBy(g => g.Key))
        {
            // OrderBy keeps the order of rows from one day.
            var last = day.OrderBy(n => n.RowDate).Last();
            var others = day.Select(n => n.RateBp).Where(bp => bp != last.RateBp).Distinct().Order().ToList();
            // Two notes that disagree are said even where the one that holds changes nothing.
            if (steps.Count > 0 && steps[^1].RateBp == last.RateBp && others.Count == 0) continue;
            steps.Add(new(day.Key, last.RateBp, others, last.Confirms));
        }

        return steps;
    }
}
