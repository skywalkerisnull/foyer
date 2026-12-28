namespace Prospera.Server.Budgets;

/// <summary>
/// The weeks, which start on the day the home chose (<see cref="WeekRule"/>), and the daily record: how a weekly amount divides over its days, so that
/// weeks and months are two groupings of the same whole cents.
/// </summary>
public static class BudgetCalendar
{
    /// <summary>What a yearly number of times is divided by to give a week.</summary>
    private const int WeeksPerYear = 52;

    /// <summary>The first day of the week a day is in.</summary>
    /// <param name="starts">The day weeks start on.</param>
    public static DateOnly WeekStart(DateOnly day, DayOfWeek starts) => DateOnly.FromDayNumber(day.DayNumber - ((int)day.DayOfWeek - (int)starts + 7) % 7);

    /// <summary>The first and last day of the month a day is in.</summary>
    public static (DateOnly First, DateOnly Last) MonthOf(DateOnly day) =>
        (new(day.Year, day.Month, 1), new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month)));

    /// <summary>The weeks between two days, the first and the last cut off there.</summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> WeeksOf(DateOnly from, DateOnly to, DayOfWeek starts)
    {
        var weeks = new List<(DateOnly, DateOnly)>();
        for (var first = from; first <= to;)
        {
            var last = WeekStart(first, starts).AddDays(6);
            weeks.Add((first, last < to ? last : to));
            first = last.AddDays(1);
        }

        return weeks;
    }

    /// <summary>
    /// The parts of a weekly amount that belong to the days from one date to another, both included; zero when the second is before the first. Any seven
    /// days in a row total the amount exactly.
    /// </summary>
    /// <param name="counted">
    /// The day the amount runs from, which the sevens are counted from. It is the amount's own and not the calendar's, so that no day's part, and no balance,
    /// is another one when the home's weeks start on another day.
    /// </param>
    public static long PartsBetween(long weeklyCents, DateOnly from, DateOnly to, DateOnly counted)
    {
        if (to < from) return 0;
        if (from < counted) throw new ArgumentOutOfRangeException(nameof(from), "The amount doesn't run yet.");
        var (start, end) = (from.DayNumber - counted.DayNumber, to.DayNumber + 1 - counted.DayNumber);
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
