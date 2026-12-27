using Prospera.Server.Budgets;

namespace Prospera.Server.Goals;

/// <summary>
/// Where an envelope is heading: its weekly amounts going on, changes already entered included, less the bills known to come
/// from it. It counts as <see cref="EnvelopeLedger.Shortfall"/> does: what is left has all of this week's amount in it, and each
/// later week's comes on its Monday.
/// </summary>
internal static class EnvelopePlan
{
    /// <summary>The days a recent pace looks back over: a quarter of a year, in whole weeks.</summary>
    private const int PaceDays = 13 * 7;

    /// <summary>What it holds from each day on which that changes, today first. Nothing from the day it stops.</summary>
    /// <param name="e">The envelope.</param>
    /// <param name="leftCents">What is left now, this week's amount included; zero before it starts.</param>
    /// <param name="today">Today.</param>
    /// <param name="to">The last day wanted.</param>
    /// <param name="bills">Unpaid bills, as positive amounts. What is late comes out today.</param>
    public static IReadOnlyList<(DateOnly Date, long Cents)> Steps(EnvelopeInput e, long leftCents, DateOnly today, DateOnly to, IReadOnlyList<(DateOnly Due, long Cents)> bills)
    {
        var changes = new SortedDictionary<DateOnly, long> { [today] = 0 };
        void Add(DateOnly day, long cents) => changes[day] = changes.GetValueOrDefault(day) + cents;
        if (e.StartWeek > today) Add(e.StartWeek, e.OpeningCents);
        for (var monday = BudgetCalendar.WeekStart(today).AddDays(7); monday <= to; monday = monday.AddDays(7)) Add(monday, EnvelopeLedger.WeeklyOn(e, monday));
        foreach (var (due, cents) in bills) Add(due < today ? today : due, -cents);

        var steps = new List<(DateOnly, long)>();
        var held = leftCents;
        foreach (var (day, cents) in changes)
        {
            if (day > to || e.ArchivedFrom <= day) break;
            held += cents;
            steps.Add((day, held));
        }

        if (e.ArchivedFrom is { } stops && stops <= to) steps.Add((stops, 0));
        return steps;
    }

    /// <summary>
    /// What it gained up to the end of this week, and over how many days: thirteen weeks, or all of them since it started. What was
    /// set aside before it started isn't a gain.
    /// </summary>
    public static (long Gain, int Days) Gained(EnvelopeInput e, long leftCents, DateOnly today)
    {
        var (sunday, before) = (BudgetCalendar.WeekStart(today).AddDays(6), e.StartWeek.AddDays(-1));
        var from = PaceFrom(today);
        return from <= before ? (leftCents - e.OpeningCents, sunday.DayNumber - before.DayNumber) : (leftCents - EnvelopeLedger.Recorded(e, from), PaceDays);
    }

    /// <summary>The Sunday that a pace is measured from, when the envelope is that old.</summary>
    public static DateOnly PaceFrom(DateOnly today) => BudgetCalendar.WeekStart(today).AddDays(6 - PaceDays);

    /// <summary>
    /// What more a week, from this week on and rounded up to a cent, makes up an amount by a day. Zero when no weekly amount can: the
    /// day has passed, or the envelope isn't running then.
    /// </summary>
    public static long ExtraWeekly(EnvelopeInput e, long shortCents, DateOnly today, DateOnly by)
    {
        var week = BudgetCalendar.WeekStart(today);
        var first = e.StartWeek > week ? e.StartWeek : week;
        if (shortCents <= 0 || by <= today || by < first || e.ArchivedFrom <= by) return 0;
        var weeks = (by.DayNumber - first.DayNumber) / 7 + 1;
        return (shortCents + weeks - 1) / weeks;
    }
}
