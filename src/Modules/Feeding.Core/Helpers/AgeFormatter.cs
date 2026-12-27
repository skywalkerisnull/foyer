namespace Feeding.Helpers;

/// <summary>
/// Formats a date of birth into the strings the profile hero and timeline
/// headers use. Kept as pure functions so they're trivially unit-testable
/// and don't need DI.
/// </summary>
public static class AgeFormatter
{
    /// <summary>
    /// Returns the headline age (e.g. "7 months · 12 days" or "3 weeks · 4 days").
    /// Falls back to "—" if <paramref name="dob"/> is null or in the future.
    /// </summary>
    public static string FmtAge(DateOnly? dob, DateOnly today)
    {
        if (dob is null || dob.Value > today) return "—";
        var d = dob.Value;

        // Whole months between dob and today, ignoring overflow days.
        var months = (today.Year - d.Year) * 12 + (today.Month - d.Month);
        if (today.Day < d.Day) months--;
        if (months < 0) months = 0;

        // Anniversary day in the current "age month".
        var anchor = d.AddMonths(months);
        var extraDays = today.DayNumber - anchor.DayNumber;

        if (months >= 1)
        {
            var monthsLabel = months == 1 ? "1 month" : $"{months} months";
            return extraDays == 0
                ? monthsLabel
                : $"{monthsLabel} · {extraDays} day{(extraDays == 1 ? string.Empty : "s")}";
        }

        // Under a month — show weeks + days for a more useful breakdown.
        var totalDays = today.DayNumber - d.DayNumber;
        var weeks = totalDays / 7;
        var days = totalDays % 7;
        if (weeks == 0)
        {
            return totalDays == 1 ? "1 day" : $"{totalDays} days";
        }
        var weeksLabel = weeks == 1 ? "1 week" : $"{weeks} weeks";
        return days == 0 ? weeksLabel : $"{weeksLabel} · {days} day{(days == 1 ? string.Empty : "s")}";
    }

    /// <summary>Total days since birth (e.g. "217 days old"). Returns "—" if null/future.</summary>
    public static string FmtDaysOld(DateOnly? dob, DateOnly today)
    {
        if (dob is null || dob.Value > today) return "—";
        var n = today.DayNumber - dob.Value.DayNumber;
        return n == 1 ? "1 day old" : $"{n} days old";
    }
}
