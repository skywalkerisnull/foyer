using System.ComponentModel;
using ModelContextProtocol.Server;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Mcp;

internal sealed record Overview(string Today, IReadOnlyList<PersonNamed> People, IReadOnlyList<BudgetNamed> Budgets, IReadOnlyList<string> YouCanRead, IReadOnlyList<string> YouCannot);
internal sealed record PersonNamed(string Id, string Name);
internal sealed record BudgetNamed(string Id, string Name);

internal sealed record BudgetFigures(
    string Name, string View, string From, string To, string FiguresUpTo, IReadOnlyList<EnvelopeFigures> Envelopes, Money SpentOutsideEnvelopes, Money NotSortedYet, int NotSortedYetCount,
    Money IncomeSoFar, Money IncomePlanned, Money FromOtherBudgetsSoFar, Money FromOtherBudgetsPlanned, Money ToOtherBudgetsSoFar, Money ToOtherBudgetsPlanned,
    Money BillsPaid, Money BillsPlanned, WeekPlanned? PlanPerWeek, SafeFigures? SafeToSpend);
internal sealed record EnvelopeFigures(string Id, string Name, string Kind, Money CarriedIn, Money Budget, Money Spent, Money MovedIn, Money Left, Money? Over, ShortfallFigures? Shortfall);
internal sealed record ShortfallFigures(bool Estimate, Money ShortBy, string ForBill, string Due);
internal sealed record WeekPlanned(Money Income, Money FromOtherBudgets, Money ToOtherBudgets, Money Envelopes, Money NotGivenAJob);
internal sealed record SafeFigures(
    bool Estimate, string Means, Money? Amount, string? NextPay, Money InAccounts, Money LowestAhead, string? LowestAheadOn, Money HeldForLaterBills, Money LeftInEnvelopes,
    IReadOnlyList<DueFigures> StillDue, int MissedBills, int AccountsWithOldRecords);
internal sealed record DueFigures(string Name, string Kind, string Due, Money Amount, bool Late);

internal sealed record BillList(string From, string To, IReadOnlyList<BillDue> Items);
internal sealed record BillDue(string ItemId, string Name, string Kind, string Due, Money Amount, string State, string Account, string? OtherAccount);

internal sealed record GoalList(bool ForecastMissing, IReadOnlyList<GoalFigures> Goals);
internal sealed record GoalFigures(string Name, string Kind, Money Target, string? WantedBy, Money Now, string PartDone, string Status, GoalAhead? Ahead);
internal sealed record GoalAhead(bool Estimate, string? ReachedOn, Money ShortBy, Money ExtraPerWeekNeeded);

/// <summary>The budget, what is due and the goals.</summary>
[McpServerToolType]
internal sealed class BudgetTools(ProsperaApiClient api, AssistantNote note, HouseholdClock clock)
{
    public enum BudgetSpan { Week, Month }

    [McpServerTool(Name = "get_overview", Title = "Overview", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Start here. Today's date where the household lives, the people and the budgets with their ids, and what you can and can't see.")]
    public async Task<Overview> OverviewAsync(CancellationToken ct)
    {
        var people = (await api.ListPeopleAsync(ct)).Select(p => new PersonNamed(p.Id, Said.Name(p.DisplayName))).ToList();
        var budgets = (await api.ListBudgetsAsync(ct)).Select(b => new BudgetNamed(b.Id, Said.Name(b.Name))).ToList();
        note.Rows = people.Count + budgets.Count;
        return new(DayText.ForInput(clock.Today()), people, budgets,
            ["budgets and what is safe to spend", "bills, income and whether they are paid", "goals", "accounts and balances", "net worth", "spending by category", "the forecast and what-ifs"],
            ["single transactions and their descriptions", "notes", "account numbers and banks", "imported files", "pay before tax, salary packaging and tax", "who changed what", "changing, saving or deleting anything"]);
    }

    [McpServerTool(Name = "get_budget", Title = "Budget", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("One budget for a week or a month: each envelope's amount, what was spent and what is left, income and bills so far and planned. "
        + "For the week or month that holds today it also has how much is safe to spend until the next pay, and how that was worked out.")]
    public async Task<BudgetFigures> BudgetAsync(
        [Description("The budget's id from get_overview. Leave out for the joint budget.")] string budget = "",
        [Description("week (Monday to Sunday) or month.")] BudgetSpan view = BudgetSpan.Week,
        [Description("Any day in that week or month, YYYY-MM-DD. Leave out for today.")] string date = "",
        CancellationToken ct = default)
    {
        var day = date.Length == 0 ? (DateOnly?)null : Said.ReadDay("date", date);
        (note.From, note.To) = (day, day);
        var budgets = await api.ListBudgetsAsync(ct);
        var id = budget.Length == 0 ? "" : Said.ReadId("budget", budget);
        var named = (id.Length == 0 ? budgets.FirstOrDefault(b => b.PersonId.Length == 0) : budgets.FirstOrDefault(b => b.Id == id)) ?? throw new AssistantRefusal("budget: there is none with this id. Take it from get_overview.");
        var period = await api.GetBudgetPeriodAsync(new() { BudgetId = named.Id, View = view == BudgetSpan.Month ? BudgetView.Month : BudgetView.Week, Date = day.ToProto() }, ct);
        (note.From, note.To, note.Rows) = (period.From.ToDay(), period.To.ToDay(), period.Envelopes.Count);
        return new(
            Said.Name(named.Name), Said.Words(view), Said.Day(period.From), Said.Day(period.To), Said.Day(period.AsAt),
            [.. period.Envelopes.Select(e => new EnvelopeFigures(
                e.EnvelopeId, Said.Name(e.Name), Said.Words(e.Kind), Said.Money(e.CarriedInCents), Said.Money(e.BudgetCents), Said.Money(e.SpentCents), Said.Money(e.MovedCents), Said.Money(e.LeftCents),
                e.OverCents > 0 ? Said.Money(e.OverCents) : null,
                e.Shortfall is { } s ? new(true, Said.Money(s.Cents), Said.Name(s.Bill.Name), Said.Day(s.Bill.Due)) : null))],
            Said.Money(period.NoEnvelopeCents), Said.Money(period.UnsortedCents), period.UnsortedCount,
            Said.Money(period.IncomeActualCents), Said.Money(period.IncomePlannedCents), Said.Money(period.ContributionsInActualCents), Said.Money(period.ContributionsInPlannedCents),
            Said.Money(period.ContributionsOutActualCents), Said.Money(period.ContributionsOutPlannedCents), Said.Money(period.BillsActualCents), Said.Money(period.BillsPlannedCents),
            period.WeeklyPlan is { } plan
                ? new(Said.Money(plan.IncomeCents), Said.Money(plan.ContributionsInCents), Said.Money(plan.ContributionsOutCents), Said.Money(plan.EnvelopesCents), Said.Money(plan.NotGivenAJobCents)) : null,
            period.SafeToSpend is { } safe ? Safe(safe) : null);
    }

    [McpServerTool(Name = "list_bills", Title = "Bills and income", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The bills, income and regular transfers due between two dates, and whether each is paid, due, late (up to 14 days), missed or skipped. Amounts are what was planned: positive for money in, negative for money out. Income is after tax.")]
    public async Task<BillList> BillsAsync(
        [Description("The first date, YYYY-MM-DD.")] string from, [Description("The last date, YYYY-MM-DD, at most 12 months later.")] string to, CancellationToken ct)
    {
        var (first, last) = Said.ReadPeriod(note, from, to);
        var due = await api.ListOccurrencesAsync(new() { From = first, To = last }, ct);
        var accounts = (await api.ListAccountsAsync(includeClosed: true, ct)).ToDictionary(a => a.Id, a => Said.Name(a.Name));
        note.Rows = due.Count;
        return new(Said.Day(first), Said.Day(last),
            [.. due.Select(o => new BillDue(o.ItemId, Said.Name(o.Name), Said.Kind(o.Kind), Said.Day(o.Due), Said.Money(o.PlannedCents), Said.Words(o.State),
                accounts.GetValueOrDefault(o.AccountId, ""), accounts.GetValueOrDefault(o.OtherAccountId)))]);
    }

    [McpServerTool(Name = "list_goals", Title = "Goals", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The household's goals in their order: an amount to save, or a debt to bring down. How far along each is, and an estimate of when it is reached.")]
    public async Task<GoalList> GoalsAsync(CancellationToken ct)
    {
        var answer = await api.ListGoalProgressAsync(ct: ct);
        note.Rows = answer.Goals.Count;
        return new(answer.ForecastRefused.Length > 0,
            [.. answer.Goals.Select(g => new GoalFigures(
                Said.Name(g.Goal.Name), g.IsDebt ? "pay down to" : "save", Said.Money(g.Goal.TargetCents), Said.DayOrNone(g.Goal.TargetDate), Said.Money(g.NowCents), Said.Percent(g.ProgressBp),
                Said.Words(g.Status), new(true, Said.DayOrNone(g.ReachedDate), Said.Money(g.ShortCents), Said.Money(g.ExtraWeeklyCents))))]);
    }

    private static SafeFigures Safe(SafeToSpend safe)
    {
        var view = SafeText.View(safe);
        return new(
            true,
            view switch
            {
                SafeView.Safe => "safe to spend until the next pay",
                SafeView.Spare => "what the accounts can spare over the next five weeks; no pay is known in them, so don't call it safe to spend",
                _ => "not set up yet, so there is no amount",
            },
            view == SafeView.NotSetUp ? null : Said.Money(safe.SafeCents), Said.DayOrNone(safe.NextPay), Said.Money(safe.CashCents), Said.Money(safe.LowPointCents), Said.DayOrNone(safe.LowPointOn),
            Said.Money(safe.HeldCents), Said.Money(safe.LeftInEnvelopesCents),
            [.. safe.Scheduled.Select(d => new DueFigures(Said.Name(d.Name), Said.Kind(d.Kind), Said.Day(d.Due), Said.Money(d.AmountCents), d.Late))],
            safe.Missed.Count, SafeText.Old(safe).Count);
    }
}
