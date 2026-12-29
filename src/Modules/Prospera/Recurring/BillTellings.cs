namespace Prospera.Server.Recurring;

/// <summary>Which of the times it is that someone is told of a bill.</summary>
public enum BillTelling
{
    /// <summary>Well ahead, for a big one.</summary>
    Early,
    /// <summary>Shortly before.</summary>
    Last,
}

/// <summary>What someone wants to be told of, and when. Amounts are in cents.</summary>
/// <param name="FromCents">Smaller ones aren't told of.</param>
/// <param name="Days">How long before.</param>
/// <param name="BigCents">From here on it's a big one, which is told of <paramref name="BigDays"/> before too.</param>
public sealed record TellingChoices(long FromCents, int Days, long BigCents, int BigDays, TimeOnly At, bool Everyones)
{
    /// <param name="subject">Their sign-in's.</param>
    public static TellingChoices Of(ISettings settings, string subject)
    {
        var whom = Whom.Person(subject);
        return new(settings.Get(ProsperaSettings.BillsFrom, whom) * 100L, settings.Get(ProsperaSettings.BillsDays, whom), settings.Get(ProsperaSettings.BillsBigFrom, whom) * 100L,
            settings.Get(ProsperaSettings.BillsBigDays, whom), settings.Get(ProsperaSettings.BillsAt, whom), settings.Get(ProsperaSettings.BillsWhose, whom) == ProsperaSettings.Everyones);
    }
}

/// <summary>When someone is told of a bill. How big it is decides, and how often it comes only keeps there from always being one.</summary>
public static class BillTellings
{
    /// <summary>For one that comes every month: half of the time between two.</summary>
    private const int MostDaysMonthly = 14;

    /// <summary>What there is to tell on a day, or null.</summary>
    /// <param name="today">The date for whoever is told, or where the bill is.</param>
    public static BillTelling? On(DateOnly today, ComingBill bill, TellingChoices choices)
    {
        if (bill.Due < today || DaysBefore(bill, choices) is not var (early, last)) return null;
        var left = bill.Due.DayNumber - today.DayNumber;
        return left <= last ? BillTelling.Last : left <= early ? BillTelling.Early : null;
    }

    /// <summary>How long before it's told of, first and last; null when it isn't.</summary>
    private static (int Early, int Last)? DaysBefore(ComingBill bill, TellingChoices choices)
    {
        // What was said of this bill goes before what goes by its size.
        if (bill.RemindDays is { } said) return said < 0 ? null : (said, said);
        var perYear = new Forecasting.Schedule(bill.Frequency, bill.Due).PerYear;
        if (perYear > 12 || bill.SizeCents < choices.FromCents) return null;
        var most = perYear == 12 ? MostDaysMonthly : int.MaxValue;
        return (Math.Min(bill.SizeCents >= choices.BigCents ? choices.BigDays : choices.Days, most), Math.Min(choices.Days, most));
    }

    public static bool IsTheirs(this ComingBill bill, Guid person, TellingChoices choices) => choices.Everyones || bill.Owners.Count != 1 || bill.Owners[0] == person;
}
