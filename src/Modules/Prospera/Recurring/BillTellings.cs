namespace Prospera.Server.Recurring;

/// <summary>Which of the times it is that someone is told of a bill.</summary>
public enum BillTelling
{
    /// <summary>Well ahead, for a big one.</summary>
    Early,
    /// <summary>As far ahead as was said of the bill itself, where that is earlier than shortly before: it's told of only then.</summary>
    Once,
    /// <summary>Well ahead, a payment may have been for it, and they are asked whether it was.</summary>
    Asked,
    /// <summary>Shortly before: the last word on a date.</summary>
    Last,
    /// <summary>The last word where a payment may have been for it: it's due unless that was it. Silence mustn't lose a real bill, whether or not they were asked before.</summary>
    AskedLast,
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
    /// <summary>All there is to tell someone now, told already or not.</summary>
    /// <param name="today">The date for whoever is told, or where a bill is.</param>
    public static IReadOnlyList<(ComingBill Bill, BillTelling Telling)> ToTell(IReadOnlyList<ComingBill> bills, Guid person, TellingChoices choices, Func<ComingBill, DateOnly> today) =>
        // Of one that comes often only its next date: the later ones have their turn once that is paid or past.
        [.. bills.Where(b => b.IsTheirs(person, choices) && b.Due >= today(b)).GroupBy(b => b.What).Select(dates => dates.MinBy(b => b.Due)!)
            .Select(b => (Bill: b, Telling: On(today(b), b, choices)))
            .Where(t => t.Telling is not null).Select(t => (t.Bill, t.Telling!.Value))];

    /// <summary>What there is to tell on a day, or null.</summary>
    /// <param name="today">The date for whoever is told, or where the bill is.</param>
    public static BillTelling? On(DateOnly today, ComingBill bill, TellingChoices choices)
    {
        if (bill.Due < today || DaysBefore(bill, choices) is not var (early, last)) return null;
        var left = bill.Due.DayNumber - today.DayNumber;
        if (left > Math.Max(early, last)) return null;
        // One told of once has its last word at the shorter time too, where there is a question before it.
        var shortly = left <= Math.Min(last, choices.Days);
        if (bill.Perhaps is not null) return shortly ? BillTelling.AskedLast : BillTelling.Asked;
        return shortly ? BillTelling.Last : bill.RemindDays is null ? BillTelling.Early : BillTelling.Once;
    }

    /// <summary>
    /// Whether what was told is still so. That it's due is, well ahead, only while no payment may have been for it, and the question only while one may. A last word stays whichever it is, as
    /// there is never a second for one date.
    /// </summary>
    public static bool Holds(BillTelling told, ComingBill bill) => told switch
    {
        BillTelling.Last or BillTelling.AskedLast => true,
        BillTelling.Asked => bill.Perhaps is not null,
        _ => bill.Perhaps is null,
    };

    /// <summary>Whether someone who was told one thing, which still holds, needn't be told another.</summary>
    public static bool Covers(BillTelling told, BillTelling telling) => told is BillTelling.Last or BillTelling.AskedLast || told >= telling || (told, telling) is (BillTelling.Once, BillTelling.Last);

    /// <summary>How long before it's told of, first and last; null when it isn't.</summary>
    private static (int Early, int Last)? DaysBefore(ComingBill bill, TellingChoices choices)
    {
        // What was said of this bill goes before what goes by its size.
        if (bill.RemindDays is { } said) return said < 0 ? null : (said, said);
        var perYear = new Forecasting.Schedule(bill.Frequency, bill.Due).PerYear;
        if (perYear > 12 || bill.SizeCents < choices.FromCents) return null;
        // A big one every month, such as rent, is told of once: otherwise there would be two of it every month for ever.
        return (perYear < 12 && bill.SizeCents >= choices.BigCents ? choices.BigDays : choices.Days, choices.Days);
    }

    /// <summary>Theirs, or joint with them; everyone's where the account has no owner.</summary>
    public static bool IsTheirs(this ComingBill bill, Guid person, TellingChoices choices) =>
        choices.Everyones || bill.Owners.Count == 0 || bill.Owners.Contains(person);
}
