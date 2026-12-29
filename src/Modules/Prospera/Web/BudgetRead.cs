using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>A budget's week or month as /week and its panels show it, by the query they share.</summary>
/// <param name="At">Which budget and period.</param>
/// <param name="Names">What everything is called.</param>
/// <param name="Period">The period's figures; empty when the budget has no accounts.</param>
/// <param name="Now">The week with today in it, when today is in the period. What is safe to spend is always that week's.</param>
internal sealed record BudgetRead(BudgetAddress At, HouseholdNames Names, BudgetPeriod Period, BudgetPeriod? Now)
{
    public bool HasAccounts => At.Budget.AccountIds.Count > 0;

    public static async Task<BudgetRead> OfAsync(ProsperaApiClient api, HttpRequest request, DateOnly today, CancellationToken ct)
    {
        var names = await HouseholdNames.LoadAsync(api, ct);
        var at = BudgetAddress.Of(request.Query, names.Budgets, today, BudgetOpens.Of(request.HttpContext, names.Budgets));
        if (at.Budget.AccountIds.Count == 0) return new(at, names, new(), null);
        var periodRead = api.GetBudgetPeriodAsync(new() { BudgetId = at.Budget.Id, View = at.View, Date = at.Date.ToProto() }, ct);
        var weekRead = at is { IsMonth: true, IsNow: true } ? api.GetBudgetPeriodAsync(new() { BudgetId = at.Budget.Id, View = BudgetView.Week }, ct) : periodRead;
        await Task.WhenAll(periodRead, weekRead);
        return new(at, names, await periodRead, at.IsNow ? await weekRead : null);
    }

    /// <summary>What money can be moved between, and what each has: the budget's envelopes that haven't stopped, by their place.</summary>
    public static IReadOnlyList<Envelope> Open(IEnumerable<Envelope> envelopes, DateOnly today) => [.. envelopes.Where(e => !(e.ArchivedFrom?.ToDay() <= today))];

    /// <summary>How far through the period today is, from 0 to 1; null when today isn't in it.</summary>
    public double? Pace => At.IsNow ? (double)(At.Today.DayNumber - At.From.DayNumber + 1) / (At.To.DayNumber - At.From.DayNumber + 1) : null;

    /// <summary>The next pay, when none is due in the period and none came.</summary>
    public DateOnly? NextPay => Now is { SafeToSpend.NextPayKnown: true }
        && Period.IncomePlannedCents == 0 && Period.IncomeActualCents == 0 && Period.ContributionsInPlannedCents == 0 && Period.ContributionsInActualCents == 0 ? Now.SafeToSpend.NextPay.ToDay() : null;

    /// <summary>Why this month and this week have different amounts left. Null when they don't, or another reason is mixed in.</summary>
    public string? AgainstTheWeek()
    {
        if (!At.IsMonth || Now is null || Period.Envelopes.Count == 0 || !Now.Envelopes.Select(e => e.EnvelopeId).SequenceEqual(Period.Envelopes.Select(e => e.EnvelopeId))) return null;
        var (more, end, last) = (Period.Envelopes.Sum(e => e.LeftCents) - Now.Envelopes.Sum(e => e.LeftCents), Now.To.ToDay(), At.To);
        if (more == 0 || end == last) return null;
        return more > 0 && end < last
            ? $"The month view counts each day of {BudgetText.MonthName(last)}. It is {MoneyText.Format(more)} more than the week view, which is the budget for {Span(end.AddDays(1), last)}."
            : more < 0 && end > last ? $"The month view stops at {BudgetText.Day(last)}. It is {MoneyText.Format(-more)} less than the week view, which is the budget for {Span(last.AddDays(1), end)}."
            : null;

        static string Span(DateOnly from, DateOnly to) => from == to ? BudgetText.Day(from) : $"{BudgetText.Day(from)} to {BudgetText.Day(to)}";
    }
}

/// <summary>One envelope as its panel and the forms from it need it.</summary>
/// <param name="At">The period asked for, in the budget the envelope is in, whatever the address says.</param>
/// <param name="Names">What everything is called.</param>
/// <param name="Found">The envelope, its figures and its transactions in the period.</param>
/// <param name="All">Every envelope of the budget, stopped ones too.</param>
internal sealed record EnvelopeRead(BudgetAddress At, HouseholdNames Names, GetEnvelopeResponse Found, IReadOnlyList<Envelope> All)
{
    public Envelope Envelope => Found.Envelope;

    public bool HasStopped => Envelope.ArchivedFrom?.ToDay() <= At.Today;

    /// <summary>This week, or the envelope's first when that is still to come.</summary>
    public DateOnly NextStart => new[] { Prospera.Server.Budgets.BudgetCalendar.WeekStart(At.Today, At.Budget.WeekStarts.ToDay()), Envelope.StartWeek.ToDay() }.Max();

    /// <summary>The day a move counts from, unless another is chosen.</summary>
    public DateOnly AsAt => At.To < At.Today ? At.To : At.Today;

    public static async Task<EnvelopeRead> OfAsync(ProsperaApiClient api, HttpRequest request, Guid id, DateOnly today, CancellationToken ct)
    {
        var names = await HouseholdNames.LoadAsync(api, ct);
        var asked = BudgetAddress.Of(request.Query, names.Budgets[0], today, BudgetOpens.Of(request.HttpContext, names.Budgets));
        var found = await api.GetEnvelopeAsync(new() { Id = id.ToString(), View = asked.View, Date = asked.Date.ToProto() }, ct);
        var budget = names.Budgets.FirstOrDefault(b => b.Id == found.Envelope.BudgetId) ?? throw new ApiNotFoundException();
        return new(asked with { Budget = budget }, names, found, await api.ListEnvelopesAsync(budget.Id, includeArchived: true, ct));
    }
}
