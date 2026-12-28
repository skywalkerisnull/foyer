using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>What starting budget weeks on another day would do, in the home's own weeks and figures.</summary>
internal static class WeekStartText
{
    public static IReadOnlyList<string> Changes(DayOfWeek starts) =>
    [
        $"Weeks run from {starts} to {(DayOfWeek)(((int)starts + 6) % 7)}, past ones too, so each week's totals are for other days.",
        "What's left this week and what's safe to spend can change, because the week ends on another day.",
        "Whether an envelope or a goal keeps up is counted in the new weeks, so what it says it needs can change a little.",
        "New weekly amounts start on the new first day. Those you have already keep their dates.",
    ];

    public static IReadOnlyList<string> Stays { get; } =
    [
        "Every balance, on every day.",
        "Every transaction, envelope, weekly amount and start date.",
        "What budgets owe each other, month totals and forecasts.",
        "You can change it back at any time, and every figure is as it was.",
    ];

    /// <summary>"Mon 28 Dec to Sun 3 Jan".</summary>
    public static string Days(WeekFigures week) => $"{Day(week.From.ToDay())} to {Day(week.To.ToDay())}";

    /// <summary>The week's figures as they are and as they would be. A budget without spending envelopes has none of theirs.</summary>
    public static IEnumerable<(string Label, string Before, string After)> Rows(WeekStartEffect budget)
    {
        var (now, then) = (budget.Now, budget.Then);
        yield return ("Set for spending envelopes", MoneyText.Format(now.BudgetCents), MoneyText.Format(then.BudgetCents));
        yield return ("Spent from them so far", MoneyText.Format(now.SpentCents), MoneyText.Format(then.SpentCents));
        yield return ("Left in them", MoneyText.Format(now.LeftCents), MoneyText.Format(then.LeftCents));
        if (now.HasSafeCents && then.HasSafeCents) yield return ("Safe to spend", MoneyText.Format(now.SafeCents), MoneyText.Format(then.SafeCents));
    }

    /// <summary>
    /// The amounts that begin inside a week, from when weeks started on another day. Setting that week's amount replaces them too, so the forms name them first. The API's rule is in
    /// <see cref="Budgets.BudgetGrpcService.SetEnvelopeAmount"/>.
    /// </summary>
    public static IEnumerable<ReplacedAmount> Replaced(Envelope envelope, Budget budget)
    {
        var begins = envelope.StartWeek.ToDay();
        foreach (var amount in envelope.Amounts.OrderBy(a => a.FromWeek.ToDay()))
        {
            var from = amount.FromWeek.ToDay();
            var first = Budgets.BudgetCalendar.WeekStart(from, budget.WeekStarts.ToDay());
            if (from > first && from > begins) yield return new(first, from, amount.WeeklyCents);
        }
    }

    /// <summary>"Set for the week of Mon 28 Dec 2026, this also replaces $150.00 from Thu 31 Dec 2026."</summary>
    public static string Replaces(ReplacedAmount goes) => $"Set for the week of {Dated(goes.Week)}, this also replaces {MoneyText.Format(goes.WeeklyCents)} from {Dated(goes.From)}.";

    private static string Dated(DateOnly day) => day.ToString("ddd d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    private static string Day(DateOnly day) => day.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture);
}

/// <param name="Week">The first day of the week it begins inside.</param>
/// <param name="From">The day it begins.</param>
/// <param name="WeeklyCents">What it is.</param>
internal sealed record ReplacedAmount(DateOnly Week, DateOnly From, long WeeklyCents);
