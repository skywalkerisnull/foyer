namespace Prospera.Server.Budgets;

/// <summary>Everything an envelope's figures come from.</summary>
/// <param name="StartWeek">The day it starts on.</param>
/// <param name="OpeningCents">What was already set aside then.</param>
/// <param name="Amounts">Its weekly amounts, each from its day until the next one.</param>
/// <param name="Spending">What counts as its spending: positive for money out, negative for a refund.</param>
/// <param name="Moves">Money moved in, or out when negative.</param>
/// <param name="ArchivedFrom">The day it stops on; null while it goes on.</param>
public sealed record EnvelopeInput(
    DateOnly StartWeek,
    long OpeningCents,
    IReadOnlyList<(DateOnly FromWeek, long WeeklyCents)> Amounts,
    IReadOnlyList<(DateOnly Date, long Cents)> Spending,
    IReadOnlyList<(DateOnly Date, long Cents)> Moves,
    DateOnly? ArchivedFrom);

/// <summary>An envelope over a week or a month. Left is carried in + budget − spent + moved.</summary>
public sealed record EnvelopeFigures(long CarriedInCents, long BudgetCents, long SpentCents, long MovedCents, long LeftCents);

/// <summary>
/// An envelope's sums, all from one daily record: its opening amount, a day part of its weekly amount each day, what was
/// spent and what was moved. An archived envelope holds nothing from that day on; what it held then shows as moved out.
/// </summary>
public static class EnvelopeLedger
{
    /// <summary>
    /// The figures for a whole week or a whole month. The budget is for all of it; spending and moves are counted up to
    /// <paramref name="asAt"/>.
    /// </summary>
    public static EnvelopeFigures Figures(EnvelopeInput e, DateOnly from, DateOnly to, DateOnly asAt)
    {
        var until = asAt < to ? asAt : to;
        var carriedIn = from == DateOnly.MinValue ? e.OpeningCents : Recorded(e, from.AddDays(-1));
        var budget = BudgetBetween(e, from, to);
        var spent = Total(e.Spending, from, until);
        // Nothing stays in an archived envelope, so whatever is there when it stops goes out.
        var moved = e.ArchivedFrom <= until ? spent - carriedIn - budget : Total(e.Moves, from, until);
        return new(carriedIn, budget, spent, moved, carriedIn + budget - spent + moved);
    }

    /// <summary>What the envelope holds at the end of a day; its opening amount before it starts.</summary>
    public static long Recorded(EnvelopeInput e, DateOnly day) => e.ArchivedFrom <= day
        ? 0
        : e.OpeningCents + BudgetBetween(e, e.StartWeek, day) - Total(e.Spending, DateOnly.MinValue, day) + Total(e.Moves, DateOnly.MinValue, day);

    /// <summary>The weekly amount in force on a day: zero before the envelope starts and once it is archived.</summary>
    public static long WeeklyOn(EnvelopeInput e, DateOnly day) =>
        day < e.StartWeek || e.ArchivedFrom <= day ? 0 : e.Amounts.Where(a => a.FromWeek <= day).OrderBy(a => a.FromWeek).LastOrDefault().WeeklyCents;

    /// <summary>
    /// The most an envelope will fall short of its bills, taken in date order, and the day that is for; null when it keeps up.
    /// It gets a week's amount on each later week's first day.
    /// </summary>
    /// <param name="leftCents">What is left now, this week's amount included.</param>
    /// <param name="amountOf">Its amount for the week that starts on a day (<see cref="AmountOfWeek"/>).</param>
    /// <param name="today">Today.</param>
    /// <param name="starts">The day weeks start on.</param>
    /// <param name="bills">Unpaid bills, as positive amounts.</param>
    public static (long Cents, DateOnly Due)? Shortfall(long leftCents, Func<DateOnly, long> amountOf, DateOnly today, DayOfWeek starts, IReadOnlyList<(DateOnly Due, long Cents)> bills)
    {
        (long Cents, DateOnly Due)? worst = null;
        var (needed, held, week) = (0L, leftCents, BudgetCalendar.WeekStart(today, starts).AddDays(7));
        foreach (var day in bills.GroupBy(b => b.Due).OrderBy(g => g.Key))
        {
            needed += day.Sum(b => b.Cents);
            for (; week <= day.Key; week = week.AddDays(7)) held += amountOf(week);
            var missing = needed - held;
            if (missing > (worst?.Cents ?? 0)) worst = (missing, day.Key);
        }

        return worst;
    }

    /// <summary>What it gets for the week that starts on a day. An amount that starts in the middle of the week counts for its own days alone.</summary>
    public static long AmountOfWeek(EnvelopeInput e, DateOnly week) => BudgetBetween(e, week, week.AddDays(6));

    /// <summary>Its day parts between two days: each day's from the amount in force then, and none before it starts or once it is archived.</summary>
    public static long BudgetBetween(EnvelopeInput e, DateOnly from, DateOnly to)
    {
        if (from < e.StartWeek) from = e.StartWeek;
        long total = 0;
        var amounts = e.Amounts.OrderBy(a => a.FromWeek).ToList();
        for (var i = 0; i < amounts.Count; i++)
        {
            var first = amounts[i].FromWeek > from ? amounts[i].FromWeek : from;
            var last = to;
            if (i + 1 < amounts.Count && amounts[i + 1].FromWeek <= last) last = amounts[i + 1].FromWeek.AddDays(-1);
            if (e.ArchivedFrom <= last) last = e.ArchivedFrom.Value.AddDays(-1);
            total += BudgetCalendar.PartsBetween(amounts[i].WeeklyCents, first, last, amounts[i].FromWeek);
        }

        return total;
    }

    private static long Total(IReadOnlyList<(DateOnly Date, long Cents)> entries, DateOnly from, DateOnly to) =>
        entries.Where(e => e.Date >= from && e.Date <= to).Sum(e => e.Cents);
}
