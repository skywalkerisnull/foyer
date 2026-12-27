namespace Prospera.Server.Flows;

/// <summary>A period, and a day in each of those beside it; null where there is none.</summary>
/// <param name="Ongoing">Whether more may still come.</param>
internal sealed record FlowDates(DateOnly From, DateOnly To, bool Ongoing, DateOnly? Earlier, DateOnly? Later)
{
    /// <param name="first">The first day any account was open; null when there is none.</param>
    public static FlowDates Month(DateOnly date, DateOnly today, DateOnly? first)
    {
        var from = new DateOnly(date.Year, date.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        return new(from, to, to >= today, first < from ? from.AddDays(-1) : null, to < today ? to.AddDays(1) : null);
    }

    /// <summary>From the latest pay by a day to the day before the next one. Null when none had arrived by then.</summary>
    /// <param name="arrived">The days pays arrived, in any order.</param>
    public static FlowDates? PayCycle(DateOnly date, DateOnly today, IReadOnlyCollection<DateOnly> arrived)
    {
        var before = arrived.Where(d => d <= date).Distinct().OrderDescending().Take(2).ToList();
        if (before.Count == 0) return null;
        DateOnly? next = arrived.Where(d => d > date).Order().Select(d => (DateOnly?)d).FirstOrDefault();
        return new(before[0], next?.AddDays(-1) ?? today, next is null, before.Count > 1 ? before[0].AddDays(-1) : null, next);
    }
}
