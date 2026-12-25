namespace Prospera.Server.Budgets;

/// <summary>
/// Weeks from Monday to Sunday, and the daily record: how a weekly amount divides over its days, so that weeks and months are
/// two groupings of the same whole cents.
/// </summary>
public static class BudgetCalendar
{
    /// <summary>What a yearly number of times is divided by to give a week.</summary>
    private const int WeeksPerYear = 52;

    // Day number 0, 1 January of year 1, is a Monday.
    /// <summary>The Monday of the week a day is in.</summary>
    public static DateOnly WeekStart(DateOnly day) => DateOnly.FromDayNumber(day.DayNumber - day.DayNumber % 7);

    /// <summary>The first and last day of the month a day is in.</summary>
    public static (DateOnly First, DateOnly Last) MonthOf(DateOnly day) =>
        (new(day.Year, day.Month, 1), new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month)));

    /// <summary>The weeks between two days, the first and the last cut off there.</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> WeeksOf(DateOnly from, DateOnly to)
    {
        var weeks = new List<(DateOnly, DateOnly)>();
        for (var first = from; first <= to;)
        {
            var sunday = WeekStart(first).AddDays(6);
            weeks.Add((first, sunday < to ? sunday : to));
            first = sunday.AddDays(1);
        }

        return weeks;
    }

    /// <summary>The part of a weekly amount that belongs to one day. The seven parts of a week total the amount exactly.</summary>
    public static long DayPart(long weeklyCents, DateOnly day) => PartsBetween(weeklyCents, day, day);

    /// <summary>The parts of every day from one date to another, both included; zero when the second is before the first.</summary>
    public static long PartsBetween(long weeklyCents, DateOnly from, DateOnly to)
    {
        if (to < from) return 0;
        var (start, end) = (from.DayNumber, to.DayNumber + 1);
        return (end / 7 - start / 7) * weeklyCents + PartsBefore(end % 7) - PartsBefore(start % 7);

        // The parts of a week's first so many days.
        long PartsBefore(int days) => weeklyCents * days / 7;
    }

    /// <summary>
    /// An amount that comes so many times a year as an amount a week, rounded up for money out and down for money in, so a plan
    /// errs towards caution. The amount is not negative.
    /// </summary>
    public static long WeeklyEquivalent(long cents, int perYear, bool moneyOut) =>
        (cents * perYear + (moneyOut ? WeeksPerYear - 1 : 0)) / WeeksPerYear;
}
