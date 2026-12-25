namespace Prospera.Forecasting;

public enum Frequency { Once, Weekly, Fortnightly, FourWeekly, Monthly, Quarterly, HalfYearly, Yearly }

/// <summary>
/// Dates that repeat from the first one, up to and including the last. Each is counted from the first, so a schedule that starts
/// on the 31st returns to it after a short month. The first date is really the first: nothing is due before it.
/// </summary>
/// <param name="Starting">For a later part of a schedule: its dates before this one are left out, and the rest stay as they were.</param>
public sealed record Schedule(Frequency Frequency, DateOnly First, DateOnly? Last = null, DateOnly? Starting = null)
{
    /// <summary>Times a year, for spreading a yearly amount; 0 for <see cref="Frequency.Once"/>.</summary>
    public int PerYear => Frequency switch
    {
        Frequency.Weekly => 52,
        Frequency.Fortnightly => 26,
        Frequency.FourWeekly => 13,
        Frequency.Monthly => 12,
        Frequency.Quarterly => 4,
        Frequency.HalfYearly => 2,
        Frequency.Yearly => 1,
        _ => 0,
    };

    private int StepDays => Frequency switch { Frequency.Weekly => 7, Frequency.Fortnightly => 14, Frequency.FourWeekly => 28, _ => 0 };

    private int StepMonths => Frequency switch
    {
        Frequency.Monthly => 1,
        Frequency.Quarterly => 3,
        Frequency.HalfYearly => 6,
        Frequency.Yearly => 12,
        _ => 0,
    };

    /// <summary>The dates in a period, both ends included, in order.</summary>
    public IEnumerable<DateOnly> Between(DateOnly from, DateOnly to)
    {
        for (var index = IndexFrom(NotBefore(from.DayNumber)); DayAt(index) is { } day && day <= to.DayNumber; index++)
            yield return DateOnly.FromDayNumber(day);
    }

    /// <summary>The first date after this one, or null when there is none.</summary>
    public DateOnly? NextAfter(DateOnly date) =>
        DayAt(IndexFrom(NotBefore(date.DayNumber + 1))) is { } day ? DateOnly.FromDayNumber(day) : null;

    /// <summary>The dates it would have had before the first one, back to a day, latest first. None for something due once.</summary>
    public IEnumerable<DateOnly> BackTo(DateOnly day)
    {
        if (StepDays == 0 && StepMonths == 0) yield break;
        for (var back = 1; ; back++)
        {
            var date = StepDays > 0 ? First.AddDays(-back * StepDays) : First.AddMonths(-back * StepMonths);
            if (date < day) yield break;
            yield return date;
        }
    }

    /// <summary>
    /// The latest date up to a day, going back past the first: when something that already repeats was last due, though only its
    /// next date is known. Null for something due once.
    /// </summary>
    internal DateOnly? LastBy(DateOnly day)
    {
        if (StepDays > 0)
        {
            var steps = Math.DivRem(day.DayNumber - First.DayNumber, StepDays, out var over) - (over < 0 ? 1 : 0);
            var number = First.DayNumber + steps * StepDays;
            return number < 0 ? null : DateOnly.FromDayNumber(number);
        }

        if (StepMonths == 0) return null;
        var months = MonthsFromFirst(day.DayNumber);
        var back = Math.DivRem(months, StepMonths, out var rest) - (rest < 0 ? 1 : 0);
        for (; First.Year * 12 + First.Month - 1 + back * StepMonths >= 12; back--)
        {
            if (First.AddMonths(back * StepMonths) is var date && date <= day) return date;
        }

        return null;
    }

    /// <summary>How many dates a period has, both ends included.</summary>
    public int CountBetween(DateOnly from, DateOnly to) => Math.Max(0, IndexFrom(to.DayNumber + 1) - IndexFrom(NotBefore(from.DayNumber)));

    private int NotBefore(int dayNumber) => Math.Max(dayNumber, Starting?.DayNumber ?? 0);

    /// <summary>The day number of a date by its place, or null past the last.</summary>
    private int? DayAt(int index)
    {
        long day;
        if (StepMonths > 0)
        {
            var months = First.Year * 12L + First.Month - 1 + (long)index * StepMonths;
            if (months / 12 > DateOnly.MaxValue.Year) return null;
            day = First.AddMonths(index * StepMonths).DayNumber;
        }
        else if (index > 0 && StepDays == 0) return null;
        else day = First.DayNumber + (long)index * StepDays;

        return day <= (Last ?? DateOnly.MaxValue).DayNumber ? (int)day : null;
    }

    /// <summary>The place of the first date on or after a day, or the number of dates when there is none.</summary>
    private int IndexFrom(int dayNumber)
    {
        if (dayNumber <= First.DayNumber) return 0;

        // At or a little before the place, then step to it.
        var index = StepDays > 0 ? (dayNumber - First.DayNumber) / StepDays
            : StepMonths > 0 ? Math.Max(0, MonthsFromFirst(dayNumber) / StepMonths - 1)
            : 0;
        if (Last is { } last && last.DayNumber < dayNumber) return last < First ? 0 : IndexFrom(last.DayNumber) + (IsDate(last) ? 1 : 0);
        while (DayAt(index) is { } day && day < dayNumber) index++;
        return index;
    }

    private bool IsDate(DateOnly date) => DayAt(IndexFrom(date.DayNumber)) == date.DayNumber;

    private int MonthsFromFirst(int dayNumber)
    {
        var date = DateOnly.FromDayNumber(Math.Min(dayNumber, DateOnly.MaxValue.DayNumber));
        return (date.Year - First.Year) * 12 + date.Month - First.Month;
    }
}
