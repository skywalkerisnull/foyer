using Prospera.Contracts.V1;

namespace Prospera.Server.Flows;

/// <summary>A period, and a day in each of those beside it; null where there is none.</summary>
/// <param name="Ongoing">Whether more may still come.</param>
/// <param name="EarlierFrom">The first day of the one before; null when there is none, and for a pay cycle.</param>
internal sealed record FlowDates(DateOnly From, DateOnly To, bool Ongoing, DateOnly? Earlier, DateOnly? Later, DateOnly? EarlierFrom = null)
{
    /// <param name="first">The first day any account was open; null when there is none.</param>
    public static FlowDates Month(DateOnly date, DateOnly today, DateOnly? first)
    {
        var from = new DateOnly(date.Year, date.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        return first < from ? new(from, to, to >= today, from.AddDays(-1), to < today ? to.AddDays(1) : null, from.AddMonths(-1)) : new(from, to, to >= today, null, to < today ? to.AddDays(1) : null);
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

    /// <summary>Whether it is so long a time that ends on a date, whatever date that is.</summary>
    public static bool IsUpToADate(FlowPeriod period) => period is FlowPeriod.FiveWeeks or FlowPeriod.MonthToDate or FlowPeriod.FourWeeks;

    /// <summary>Whether months that end on a day of the month have one that ends on this date.</summary>
    public static bool EndsOn(DateOnly date, int day) => date.Day == Math.Min(day, DateTime.DaysInMonth(date.Year, date.Month));

    /// <summary>The time that ends on a date. The ones beside it end as long before and after, so that no day is in two of them or in none.</summary>
    /// <param name="date">The last day; today at the latest.</param>
    /// <param name="first">The first day any account was open; null when there is none.</param>
    /// <param name="day">For a month, the day of the month that they all end on.</param>
    public static FlowDates UpTo(FlowPeriod period, DateOnly date, DateOnly today, DateOnly? first, int day)
    {
        var (before, after) = (Step(period, date, day, -1), Step(period, date, day, 1));
        var from = before.AddDays(1);
        DateOnly? later = after <= today ? after : null;
        return first < from ? new(from, date, date == today, before, later, Step(period, before, day, -1).AddDays(1)) : new(from, date, date == today, null, later);
    }

    /// <summary>As long a time that begins today.</summary>
    public static (DateOnly From, DateOnly To) Coming(FlowPeriod period, DateOnly today) => (today, Step(period, today, today.Day, 1).AddDays(-1));

    private static DateOnly Step(FlowPeriod period, DateOnly date, int day, int by)
    {
        if (period != FlowPeriod.MonthToDate) return date.AddDays(by * (period == FlowPeriod.FourWeeks ? 28 : 35));
        var month = new DateOnly(date.Year, date.Month, 1).AddMonths(by);
        return month.AddDays(Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
    }
}
