using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Accounts;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using CardTerms = Prospera.Forecasting.CardTerms;
using GrowthTerms = Prospera.Forecasting.GrowthTerms;
using Indexation = Prospera.Forecasting.Indexation;
using LoanTerms = Prospera.Forecasting.LoanTerms;
using PlanAssumptions = Prospera.Forecasting.Assumptions;
using RateStep = Prospera.Forecasting.RateStep;
using Prospera.Server.Savings;
using SavingsTerms = Prospera.Forecasting.SavingsTerms;

namespace Prospera.Server.Forecasts;

/// <summary>Something the forecast had to do without, take for granted or leave out, that the household can put right.</summary>
/// <param name="Message">What was done about it, and what to enter instead.</param>
/// <param name="WeeklyCents">For an average, what it comes to a week.</param>
/// <param name="Over">For an average, the days it is of.</param>
/// <param name="Ends">For what an item's end frees, its last date. It is only worth saying of a run that goes on after it.</param>
/// <param name="TransferSuggestions">How many repayments in an average look like transfers that nobody has linked.</param>
internal sealed record Gap(ForecastGapKind Kind, string Name, string Message, Guid? AccountId = null, Guid? ItemId = null, long WeeklyCents = 0, Weeks? Over = null, int TransferSuggestions = 0, DateOnly? Ends = null)
{
    /// <summary>For one-offs, each of them.</summary>
    public IReadOnlyList<LargeOnce> OneOffs { get; init; } = [];

    /// <summary>For an average, each payment in it that may have been a one-off: the records are too short to tell.</summary>
    public IReadOnlyList<LargeOnce> Unsure { get; init; } = [];

    /// <summary>For old records, how many of the days without any are filled in.</summary>
    public int DaysFilled { get; init; }

    /// <summary>What they add to its balance, or take off when it is less than zero.</summary>
    public long FilledCents { get; init; }

    /// <summary>For an item that comes to another amount now, its latest payment.</summary>
    public Guid? LatestId { get; init; }
}

/// <summary>What a loan with terms is repaid in a year: by those, and by recurring transfers.</summary>
internal sealed record LoanRepaid(long TermsCents, long RecurringCents, Schedule Repayments);

/// <param name="ValuedOn">The date of the recorded value an account's opening balance is from, for those that go by values.</param>
/// <param name="EnteredGrowth">The growth rates that were entered for an account itself, not taken from the assumptions.</param>
/// <param name="Kinds">What each of the household's accounts is.</param>
/// <param name="Judged">How well its averages would have done. Null when that is turned off, or the records are too short.</param>
/// <param name="Answered">What people said of payments in the weeks its averages are of. None for an assistant.</param>
/// <param name="Likely">How far off the money at hand is likely to be. Null for an assistant, and when that is turned off.</param>
/// <param name="IsForAssistant">Whether an assistant asked. What is put into words later has none for it.</param>
internal sealed record BuiltPlan(Plan Plan, IReadOnlyList<Gap> Gaps, IReadOnlyDictionary<Guid, DateOnly> ValuedOn, IReadOnlyDictionary<Guid, AccountKind> Kinds,
    AssumptionsEntity Assumptions, IReadOnlyDictionary<Guid, int> EnteredGrowth, Judged? Judged = null, bool IsForAssistant = false, IReadOnlyList<AnsweredPayment>? Answered = null, PlanBuilder.LikelyRange? Likely = null)
{
    /// <summary>The same plan, run to a day. What was read for it is the same however far it goes.</summary>
    public BuiltPlan Until(DateOnly end) => this with { Plan = Plan with { End = end }, Gaps = [.. Gaps.Where(g => !(g.Ends >= end))] };
}

/// <summary>
/// Builds the plan a forecast runs from: accounts as they stood when the first day began, recurring items, and the terms and
/// details entered for forecasting. Where nothing was entered it goes by recent transactions, and says so. It only reads.
/// </summary>
public sealed partial class PlanBuilder(ProsperaDbContext db, AccountBalances balances, RecurringOccurrences occurrences, BudgetLines budgetLines, HouseholdReading reading, HomeChoices home)
{
    /// <summary>What is only about pay before tax, tax or super, so it says nothing about a plan without them.</summary>
    private static readonly HashSet<ForecastGapKind> AboutTax =
    [
        ForecastGapKind.PayWithoutPerson, ForecastGapKind.NoPayDetails, ForecastGapKind.PayAmountNotUsed, ForecastGapKind.SuperLeftOut,
        ForecastGapKind.RentalInterestLeftOut, ForecastGapKind.RentalInterestFromHistory, ForecastGapKind.EarnedBeforeLeftOut,
    ];

    /// <summary>The plan from a day on. <see cref="BuiltPlan.Until"/> says how far.</summary>
    internal async Task<BuiltPlan> BuildAsync(DateOnly start, CancellationToken ct)
    {
        // Who asks decides, never what they ask, and every forecast begins here. What an assistant sees must be the same whatever
        // someone earns before tax (ADR-0004).
        var withoutTax = reading.ForAssistant;
        // Everything is read as at one moment, so a change saved meanwhile is all in or all out. A caller's own transaction will do.
        await using var moment = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
        var gaps = new List<Gap>();
        var assumptions = await db.Assumptions.AsNoTracking().SingleOrDefaultAsync(ct) ?? new();
        var deductions = withoutTax ? [] : await db.PersonTax.AsNoTracking().ToDictionaryAsync(p => p.PersonId, p => p.OtherDeductionsYearlyCents, ct);
        var people = (await db.People.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct))
            .Select((p, i) => new PlanPerson(p.Id, p.DisplayName, i, deductions.GetValueOrDefault(p.Id))).ToList();

        var stored = await db.Accounts.AsNoTracking().Include(a => a.Shares).Where(a => a.ClosedOn == null).OrderBy(a => a.Id).ToListAsync(ct);
        var items = await occurrences.ItemsAsync(ct);
        var outside = await OutsideAsync(stored, items, start, ct);
        stored.RemoveAll(a => outside.ContainsKey(a.Id));
        var linked = await db.LinkedAsync([.. stored.Select(a => a.Id)], ct);
        var opening = await balances.DetailAsync(db.Accounts, start.AddDays(-1), ct);
        // One that opens on the first day has no balance the day before.
        var first = await balances.DetailAsync(db.Accounts, start, ct);
        var terms = await db.AccountTerms.AsNoTracking().Include(t => t.RateSteps).Include(t => t.Offsets).AsSplitQuery().ToDictionaryAsync(t => t.AccountId, ct);
        var order = people.ToDictionary(p => p.Id, p => p.CreatedOrder);
        var open = stored.ToDictionary(a => a.Id);
        var accounts = new List<PlanAccount>();
        var entered = new Dictionary<Guid, int>();
        foreach (var account in stored)
        {
            var balance = opening.GetValueOrDefault(account.Id) ?? OpeningOf(account, start, first.GetValueOrDefault(account.Id));
            if (balance is null) gaps.Add(new(ForecastGapKind.NoBalance, account.Name, "It has no balance yet, so it starts from zero. Record what it is worth.", account.Id));
            var own = terms.GetValueOrDefault(account.Id) is { } t && t.Kind == account.Kind.Terms() ? t : null;
            if (own is { Kind: TermsKind.Growth, YearlyRateBp: { } growth }) entered.Add(account.Id, growth);
            var runsOn = Terms(account, own, assumptions, open, [.. linked[account.Id].Select(l => l.Days)], start, gaps);
            // The engine pays an offset nothing. One that has a rate is paid it on the days that it isn't linked, which its terms say.
            accounts.Add(new(account.Id, account.Name, runsOn is SavingsTerms ? AccountType.Savings : account.Kind.PlanType(), balance?.Cents ?? 0,
                [.. account.Shares.Select(s => new Owner(s.PersonId, s.BasisPoints, order[s.PersonId]))], runsOn));
        }

        var records = await RecordsAsync(open, opening, start, ct);
        var due = await occurrences.BetweenAsync(records.DueFrom(items), start.AddDays(occurrences.Match.Margin), ct);
        var skipped = await SkippedAsync(items, due, start, ct);
        // Without its details, a pay is income: what the item says arrives, rising with wages.
        var pays = withoutTax ? [] : await db.PayDetails.AsNoTracking().ToDictionaryAsync(p => p.RecurringItemId, ct);
        var rentals = await db.RentalDetails.AsNoTracking().Include(r => r.Flows).ToListAsync(ct);
        // What an account of another kind had is kept, but isn't used.
        rentals.RemoveAll(r => open.GetValueOrDefault(r.PropertyAccountId)?.Kind != AccountKind.Property);
        var rentalOf = rentals.SelectMany(r => r.Flows).ToDictionary(f => f.RecurringItemId, f => f.PropertyAccountId);
        // What a loan's or card's own terms repay isn't paid again by an item.
        var repaid = accounts.Where(a => a.Terms is LoanTerms or CardTerms).Select(a => a.Id).ToHashSet();

        // One without terms stays at what is owed today, so nothing may be put on it or taken off it.
        var still = accounts.Where(a => a is { Type: AccountType.Loan or AccountType.Card, Terms: null }).Select(a => a.Id).ToHashSet();
        IReadOnlyList<RecurringItemEntity> every = [.. items];
        // An item on a closed account is over. Its past still belongs to the first tax year, but its account isn't in the plan.
        items.RemoveAll(i => !open.ContainsKey(i.AccountId) || (i.OtherAccountId is { } other && !open.ContainsKey(other)));
        // Transfers into a loan with terms make up the repayment those terms make, and only what is above it is paid besides. A card's terms pay all it needs.
        var byTerms = items.Where(i => TermRepayments.To(i, start) is { } to && repaid.Contains(to)).Select(i => i.Id).ToHashSet();
        var (toward, byLoan) = (new Dictionary<Guid, (long Cents, LoanTerms Terms)>(), new Dictionary<Guid, LoanRepaid>());
        foreach (var account in accounts)
        {
            if (account.Terms is not LoanTerms loan) continue;
            var held = loan.Offsets.Where(o => loan.OffsetDays is null || loan.OffsetDays.Where(d => d.Account == o).All(d => d.Days.Has(start)) || loan.OffsetDays.Any(d => d.Account == o && d.Days.Has(start)))
                .Sum(o => Math.Max(0, accounts.Find(a => a.Id == o)?.OpeningCents ?? 0));
            var yearly = TermRepayments.Yearly(loan, -account.OpeningCents, held, start);
            var into = items.Where(i => TermRepayments.To(i, start) == account.Id && TermRepayments.GoesOn(i, start))
                .Select(i => new IntoLoan(i.Id, TermRepayments.From(i, start), Math.Abs(i.AmountNext(start).AmountCents), i.Schedule.PerYear)).ToList();
            byLoan.Add(account.Id, new(yearly, into.Sum(i => i.Cents * i.PerYear), loan.Repayments));
            if (yearly == 0) continue;
            foreach (var part in TermRepayments.Of(into, loan.PaidFrom, yearly, loan.Repayments.PerYear))
            {
                toward.Add(part.Transfer.Item, (part.TowardCents, loan));
                if (part.TowardCents == 0) byTerms.Remove(part.Transfer.Item);
            }
        }

        var catchUp = await CatchUpAsync(items, due, pays, records, accounts, byTerms, byLoan, gaps, ct);
        accounts = [.. accounts.Select(a => a with { Known = catchUp.Known.GetValueOrDefault(a.Id) })];
        var budgets = await BudgetsAsync(open, start, ct);
        var paidDown = await PaidDownAsync([.. accounts.Where(a => a.Type == AccountType.Loan && still.Contains(a.Id))], catchUp.Flows, open, start, gaps, ct);

        var (planPays, flows) = (new List<Pay>(), new List<Flow>());
        var before = await BeforeAsync([.. items.Where(i => rentalOf.ContainsKey(i.Id) || (pays.ContainsKey(i.Id) && i is { Kind: RecurringKind.Income, PersonId: not null }))], start, ct);
        var (paysBefore, flowsBefore) = (new List<PaidBefore<Pay>>(), new List<PaidBefore<Flow>>());
        foreach (var item in items.OrderBy(i => i.Id))
        {
            var schedules = Without(item.Schedule, skipped.GetValueOrDefault(item.Id, []));
            if (pays.GetValueOrDefault(item.Id) is { } pay)
            {
                if (item is { Kind: RecurringKind.Income, PersonId: { } earner })
                {
                    var super = pay.SuperAccountId is { } id && open.GetValueOrDefault(id)?.Kind == AccountKind.Super ? pay.SuperAccountId : null;
                    if (super is null && pay.SuperAccountId is not null && item.Schedule.NextAfter(start.AddDays(-1)) is not null)
                    {
                        gaps.Add(new(ForecastGapKind.SuperLeftOut, item.Name, "The super account it pays into is closed or isn't a super account any more, so its super isn't in the forecast. Choose an open one in its pay details.", ItemId: item.Id));
                    }

                    var plain = new Pay(item.Id, earner, item.Name, item.AccountId, pay.GrossYearlyCents, item.Schedule, pay.NetPerPayCents, pay.SacrificePerPayCents, super);
                    planPays.AddRange(schedules.Select(s => plain with { Schedule = s }));
                    if (before.TryGetValue(item.Id, out var paid)) paysBefore.Add(new(plain, paid.Times, paid.Assumed));
                    if (UnusedAmount(item, pay, start) is { } unused) gaps.Add(new(ForecastGapKind.PayAmountNotUsed, item.Name, unused, ItemId: item.Id));
                    continue;
                }

                gaps.Add(new(ForecastGapKind.PayWithoutPerson, item.Name, "It has pay details but isn't a person's income, so no tax or super is worked out for it. Say whose income it is.", ItemId: item.Id));
            }

            var flow = ToFlow(item, start, rentalOf.TryGetValue(item.Id, out var property) ? property : null);
            if (flow is { Kind: FlowKind.Transfer, ToAccount: { } to } && toward.TryGetValue(item.Id, out var own))
            {
                IntoLoan(item, flow, to, own.Cents, own.Terms, schedules);
                continue;
            }

            if (byTerms.Contains(item.Id) && flow.ToAccount is { } card)
            {
                if (TermRepayments.GoesOn(item, start)) gaps.Add(new(ForecastGapKind.RepaidByTerms, item.Name, $"{open[card].Name} is repaid by its own terms, so this transfer is left out.", card, item.Id));
                continue;
            }

            if (item is { Kind: RecurringKind.Income, PersonId: not null } && flow.RentalId is null && item.Schedule.NextAfter(start.AddDays(-1)) is not null)
            {
                gaps.Add(new(ForecastGapKind.NoPayDetails, item.Name,
                    "It is taken to be after tax and to rise with wages. If it is a pay, enter the pay before tax so that tax and super can be worked out.", ItemId: item.Id));
            }

            if (Standing(flow, still, paidDown, budgets) is not { } kept) continue;
            flows.AddRange(schedules.SelectMany(s => Stepped(kept with { Schedule = Until(s, kept.Schedule.Last) }, item, start)));
            if (kept.RentalId is not null && before.TryGetValue(item.Id, out var had)) flowsBefore.Add(new(kept, had.Times, had.Assumed));
        }

        // Money to and from an account that is only a name comes from outside the forecast, or leaves it: nothing says what is in that account.
        foreach (var item in every.Where(i => i.Kind == RecurringKind.Transfer).OrderBy(i => i.Id))
        {
            var sent = ToFlow(item, start, null);
            var (from, to) = (sent.Account, sent.ToAccount!.Value);
            if (outside.ContainsKey(from) == outside.ContainsKey(to) || !(open.ContainsKey(from) || open.ContainsKey(to)) || !TermRepayments.GoesOn(item, start)) continue;
            var comes = outside.ContainsKey(from);
            if (comes && repaid.Contains(to))
            {
                gaps.Add(new(ForecastGapKind.RepaidByTerms, item.Name, $"{open[to].Name} is repaid by its own terms, so this transfer is left out.", to, item.Id));
                continue;
            }

            gaps.Add(new(ForecastGapKind.TransfersFromHistory, item.Name,
                $"{outside[comes ? from : to]} has no transactions here, so this is taken as money {(comes ? "from" : "to")} outside. {(comes ? "" : "What it saves isn't in the figures. ")}Import that account's transactions to forecast it too.", comes ? to : from, item.Id));
            if (Standing(comes ? sent with { Kind = FlowKind.Income, Account = to, ToAccount = null } : sent with { Kind = FlowKind.Bill, ToAccount = null }, still, paidDown, budgets) is not { } kept) continue;
            flows.AddRange(Without(item.Schedule, skipped.GetValueOrDefault(item.Id, [])).SelectMany(s => Stepped(kept with { Schedule = s }, item, start)));
        }

        // An envelope of the budget that pays a loan has the terms' repayment taken off it by itself. In another budget's, all of a transfer comes off.
        RecurringItemEntity? Enveloped(RecurringItemEntity item) => !toward.TryGetValue(item.Id, out var own) ? byTerms.Contains(item.Id) ? null : item
            : BudgetHaving(TermRepayments.From(item, start)) != BudgetHaving(own.Terms.PaidFrom) ? item : own.Cents == 0 ? item : TermRepayments.Besides(item, own.Cents);

        Guid? BudgetHaving(Guid account) => budgets.FirstOrDefault(b => b.Accounts.Contains(account))?.Scheme.Budget.Id;

        // The part for the terms goes to the account they take their repayment from, when it comes from another, so that each account pays what it does.
        void IntoLoan(RecurringItemEntity item, Flow flow, Guid loan, long cents, LoanTerms terms, IReadOnlyList<Schedule> schedules)
        {
            var (name, from, besides) = (open[loan].Name, flow.Account, TermRepayments.Besides(item, cents));
            var now = Math.Max(0, flow.AmountCents - cents);
            if (cents > 0)
            {
                gaps.Add(new(ForecastGapKind.RepaidByTerms, item.Name, (now > 0 ? $"{Web.MoneyText.Format(cents)} of it each time" : "It") + (from == terms.PaidFrom
                    ? $" is the repayment that {name}'s own terms make, so it isn't paid as well."
                    : $" goes to {open[terms.PaidFrom].Name}, which {name}'s own terms say pays it, towards that repayment. It isn't paid as well."), loan, item.Id));
                if (from != terms.PaidFrom && Standing(flow with { ToAccount = terms.PaidFrom, Debt = loan }, still, paidDown, budgets) is { } brought)
                {
                    flows.AddRange(schedules.SelectMany(s => Stepped(brought with { Id = besides is null ? item.Id : Between(item.Id, loan), Schedule = s }, item, start, all => Math.Min(all, cents))));
                }
            }

            if (besides is null || Standing(flow, still, paidDown, budgets) is not { } extra) return;
            flows.AddRange(schedules.SelectMany(s => Stepped(extra with { Schedule = s }, item, start, all => Math.Max(0, all - cents))));
            if (now == 0) return;
            gaps.Add(new(ForecastGapKind.PaidBesidesTerms, item.Name, (cents > 0 ? $"{Web.MoneyText.Format(now)} of it each time" : "All of it")
                + $" is paid besides what {name}'s own terms repay, until it is cleared, because your recurring transfers to it come to more than that.", loan, item.Id, now * item.Schedule.PerYear / 52));
        }

        var paidNone = stored.Where(a => a.NoInterest || linked[a.Id].On(start) is not null).Select(a => a.Id).ToHashSet();
        var history = await HistoryAsync(budgets, open, outside, accounts, paidNone, items, every, repaid, still, paidDown, byLoan, taxed: planPays.Count > 0, records, start, gaps, ct);
        flows.AddRange([.. paidDown.Values.SelectMany(p => p.Flows), .. history.Flows]);
        flows.AddRange(catchUp.Flows);

        var interest = await RentalInterestAsync(rentals, still, open, items, start, gaps, ct);
        var enveloped = EnvelopeLines(budgets, [.. items.Select(Enveloped).OfType<RecurringItemEntity>(), .. every.Where(i => i.OtherAccountId is { } to && open.ContainsKey(i.AccountId) && outside.ContainsKey(to))], accounts, history.Covered, history.Spends, start, gaps);
        AddMissing(enveloped, budgets, history.Went, byLoan, records, start, flows, history.Filled);
        SayFilled(records, history.Filled, gaps);
        var plan = new Plan(start, start, people, accounts, planPays, flows, [.. enveloped, .. history.Spending],
            [.. rentals.Select(r => new Rental(r.PropertyAccountId, r.PropertyAccountId, r.LoanAccountId is { } loan && open.GetValueOrDefault(loan)?.Kind.Terms() == TermsKind.Loan ? loan : null, r.CapitalWorksYearlyCents, r.LossesReduceOtherIncome,
                InterestYearlyCents: interest.GetValueOrDefault(r.PropertyAccountId), InterestUntil: r.LoanAccountId is { } owed ? paidDown.GetValueOrDefault(owed)?.Last : null))],
            new PlanAssumptions(RisesOn(home), assumptions.InflationBp, assumptions.WageGrowthBp, null, assumptions.SettlementMonth, assumptions.SettlementDay), new(paysBefore, flowsBefore, await EarnedAsync(accounts, open, start, gaps, ct)));
        var valued = opening.Where(b => b.Value.ValueDate is not null && open.ContainsKey(b.Key)).ToDictionary(b => b.Key, b => b.Value.ValueDate!.Value);
        // An assistant has better figures for it, and neither what was left out nor why.
        if (withoutTax) (plan, gaps) = (WithoutTax(plan), [.. ForAssistant(gaps)]);
        return new(plan, gaps, valued, stored.ToDictionary(a => a.Id, a => a.Kind), assumptions, entered, withoutTax ? null : history.Judged, withoutTax, withoutTax ? [] : history.Answered, withoutTax ? null : Completed(history.Likely, history.Filled, records, start));
    }

    /// <summary>
    /// Accounts that are only a name (<see cref="NamedAccounts"/>) and have money moved to or from them, with what they are called. A balance of zero that
    /// money only leaves would fall below it for ever. One that something else is paid into or from is taken as it is.
    /// </summary>
    private async Task<Dictionary<Guid, string>> OutsideAsync(List<AccountEntity> stored, IReadOnlyList<RecurringItemEntity> items, DateOnly start, CancellationToken ct)
    {
        var names = (await db.OutsideNamesAsync(start, ct)).ToHashSet();
        if (names.Count == 0) return [];
        var moved = (await db.Transactions.Where(t => t.TransferAccountId != null && names.Contains(t.TransferAccountId.Value)).Select(t => t.TransferAccountId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        moved.UnionWith(items.Where(i => i.Kind == RecurringKind.Transfer).SelectMany(i => new[] { i.AccountId, i.OtherAccountId!.Value }));
        moved.ExceptWith(items.Where(i => i.Kind != RecurringKind.Transfer).Select(i => i.AccountId));
        moved.ExceptWith(await db.AccountTerms.Select(t => t.PaidFromAccountId).Concat(db.AccountTerms.Select(t => t.IncomePaidToAccountId)).Where(id => id != null).Select(id => id!.Value).ToListAsync(ct));
        return stored.Where(a => names.Contains(a.Id) && moved.Contains(a.Id)).ToDictionary(a => a.Id, a => a.Name);
    }

    /// <summary>The day each year when prices and pay rise, as the home chose.</summary>
    internal static Forecasting.YearDay RisesOn(HomeChoices home) => new(int.Parse(home.Get(ProsperaSettings.IndexMonth), CultureInfo.InvariantCulture), home.Get(ProsperaSettings.IndexDay));

    /// <summary>The plan with nothing in it that is for tax.</summary>
    private static Plan WithoutTax(Plan plan) => plan with
    {
        WithoutTax = true, Rentals = [], RunBack = null, Flows = [.. plan.Flows.Select(f => f with { Tax = FlowTax.None, RentalId = null })],
    };

    /// <summary>What an account that wasn't open the day before began the first day with; null when nothing says.</summary>
    private static AccountBalance? OpeningOf(AccountEntity account, DateOnly start, AccountBalance? onFirstDay) =>
        onFirstDay is null ? null : account.Source == BalanceSource.Transactions && account.OpeningDate == start ? new(account.OpeningBalanceCents, null) : onFirstDay;

    /// <summary>The terms an account runs on, or null for one that only holds its balance. What is missing is added to the gaps.</summary>
    private static Prospera.Forecasting.AccountTerms? Terms(AccountEntity account, AccountTermsEntity? stored, AssumptionsEntity assumptions, Dictionary<Guid, AccountEntity> open, IReadOnlyList<DaySpan> linked, DateOnly start, List<Gap> gaps)
    {
        var kind = account.Kind.Terms();
        if (kind == TermsKind.Growth)
        {
            int? assumed = account.Kind switch
            {
                AccountKind.Property => assumptions.PropertyGrowthBp,
                AccountKind.Shares => assumptions.SharesGrowthBp,
                AccountKind.Super => assumptions.SuperGrowthBp,
                AccountKind.Vehicle => assumptions.VehicleGrowthBp,
                _ => null,
            };
            // Only shares pay an income. What was entered while the account was of that kind isn't used for another.
            var yield = account.Kind == AccountKind.Shares ? stored?.IncomeYieldBp ?? 0 : 0;
            var paidTo = yield > 0 && stored!.IncomePaidToAccountId is { } to && open.ContainsKey(to) ? stored.IncomePaidToAccountId : null;
            if (yield > 0 && paidTo is null && stored!.IncomePaidToAccountId is not null)
                gaps.Add(new(ForecastGapKind.DividendsReinvested, account.Name, "The account its dividends are paid to is closed, so they stay invested here in the forecast. Choose an open account for them.", account.Id));
            return (stored?.YearlyRateBp ?? assumed) is { } rate ? new GrowthTerms(rate, yield, paidTo) : null;
        }

        if (kind is null) return null;
        if (kind == TermsKind.Savings)
        {
            // Paid none, or none any more: there is no rate to ask for either.
            var isLinked = linked.Any(l => l.Has(start));
            if (account.NoInterest || linked.Any(l => l.Has(start) && l.To is null)) return null;
            // Whether an offset account is paid any, only a rate says.
            if (stored is null && (isLinked || account.Kind == AccountKind.Offset)) return null;
        }

        if (stored is null)
        {
            gaps.Add(new(ForecastGapKind.NoTerms, account.Name, WithoutTerms(kind.Value), account.Id));
            return null;
        }

        IReadOnlyList<RateStep> rates = [.. stored.RateSteps.OrderBy(s => s.From).Select(s => new RateStep(s.From, s.RateBp))];
        if (kind == TermsKind.Savings) return new SavingsTerms(rates, stored.BonusBp ?? 0, Same<Prospera.Forecasting.BonusRule>(stored.BonusRule), linked.Count == 0 ? null : linked);
        if (stored.PaidFromAccountId is not { } paidFrom || !open.ContainsKey(paidFrom))
        {
            gaps.Add(new(ForecastGapKind.NoPayingAccount, account.Name, WithoutTerms(kind.Value, closed: true), account.Id));
            return null;
        }

        if (kind == TermsKind.Card)
            return new CardTerms(stored.CardRateBp ?? 0, stored.StatementDay!.Value, stored.DueDay!.Value, stored.PaidInFull == true, stored.SetPaymentCents ?? 0, paidFrom);
        // Those that are over change nothing from here on.
        var offsets = stored.Offsets.Where(o => !(o.To < start) && open.GetValueOrDefault(o.OffsetId)?.Kind.HoldsCash() == true).OrderBy(o => o.OffsetId).ThenBy(o => o.From).ToList();
        return new LoanTerms(rates, Same<Prospera.Forecasting.RepaymentType>(stored.RepaymentType), stored.InterestOnlyUntil, stored.TermEnds!.Value,
            new(Frequencies.FromProto(stored.RepaymentFrequency!.Value)!.Value, stored.FirstRepayment!.Value), stored.SetRepaymentCents ?? 0, paidFrom,
            [.. offsets.Select(o => o.OffsetId).Distinct()], stored.ChargeDay ?? 1, stored.FixedUntil, OffsetDays: [.. offsets.Select(o => new OffsetDays(o.OffsetId, o.Days))]);
    }

    /// <summary>What is done about an account whose terms are missing, or can't be used because the account that pays it is closed.</summary>
    private static string WithoutTerms(TermsKind kind, bool closed = false)
    {
        var (lead, ask) = closed ? ("The account it is paid from is closed, so", "Choose an open account to pay it from.") : kind switch
        {
            TermsKind.Loan => ("Without its rate and term it can't be projected, so", "Enter its rate and term."),
            TermsKind.Card => ("Without its terms", "Enter how it is paid."),
            _ => ("Without a rate", "Enter its rate."),
        };
        return kind switch
        {
            TermsKind.Loan => $"{lead} it stays at what is owed today. Its repayments are left out too, so there will be less in the account that pays them than this shows. {ask}",
            TermsKind.Card => $"{lead} it stays at what is owed today, and what is bought on it is taken straight from the everyday account. {ask}",
            _ => $"{lead} it earns no interest. {ask}",
        };
    }

    /// <summary>The engine's own enum has the contract's names. Not given is its first value.</summary>
    private static T Same<T>(Enum? value) where T : struct, Enum => Enum.TryParse<T>(value?.ToString(), out var same) ? same : default;

    /// <summary>
    /// What to say when an item's dated amount isn't in the forecast because its pay details are: one that is to start later, or
    /// one that has started and isn't the details' pay after tax. Null when there is nothing to say.
    /// </summary>
    private static string? UnusedAmount(RecurringItemEntity item, PayDetailEntity pay, DateOnly start)
    {
        const string Uses = "The forecast uses the pay details, so the new amount from";
        var now = item.AmountNext(start);
        if (item.Amounts.Where(a => a.From > now.From).MinBy(a => a.From) is { } next)
            return $"{Uses} {Day(next.From)} isn't used. To see it now, add a pay change under What if. Once it starts, change the pay before tax and after tax in its pay details.";
        return item.Amounts.Count > 1 && !now.Varies && pay.NetPerPayCents is { } net && net != now.AmountCents && now.From > item.Amounts.Min(a => a.From)
            ? $"{Uses} {Day(now.From)} isn't used. Change the pay before tax and after tax in its pay details." : null;

        static string Day(DateOnly day) => day.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>A flow at the amount in force on its next due date, and then at each amount that is to start later.</summary>
    private static IEnumerable<Flow> Stepped(Flow flow, RecurringItemEntity item, DateOnly start, Func<long, long>? part = null)
    {
        var later = item.Amounts.Where(a => a.From > item.AmountNext(start).From).OrderBy(a => a.From).ToList();
        long Of(long cents) => part is null ? cents : part(cents);
        if (part is not null) flow = flow with { AmountCents = Of(flow.AmountCents) };
        if (later.Count == 0) return part is not null && flow.AmountCents == 0 ? [] : [flow];
        List<Flow> parts = [flow with { Schedule = Until(flow.Schedule, later[0].From.AddDays(-1)) }];
        for (var i = 0; i < later.Count; i++)
        {
            var (from, schedule) = (later[i].From, flow.Schedule);
            if (!(schedule.Starting > from)) schedule = schedule with { Starting = from };
            if (i + 1 < later.Count) schedule = Until(schedule, later[i + 1].From.AddDays(-1));
            parts.Add(flow with { AmountCents = Of(Math.Abs(later[i].AmountCents)), AmountAsAt = from, Schedule = schedule });
        }

        return parts.Where(p => p.Schedule.NextAfter(start.AddDays(-1)) is not null && (part is null || p.AmountCents > 0));
    }

    private static Flow ToFlow(RecurringItemEntity item, DateOnly start, Guid? rental)
    {
        var cents = item.AmountNext(start).AmountCents;
        var amount = Math.Abs(cents);
        if (item.Kind == RecurringKind.Transfer)
        {
            var (from, to) = cents < 0 ? (item.AccountId, item.OtherAccountId!.Value) : (item.OtherAccountId!.Value, item.AccountId);
            return new(item.Id, item.Name, FlowKind.Transfer, from, to, amount, item.Schedule);
        }

        var income = item.Kind == RecurringKind.Income;
        var tax = rental is null ? FlowTax.None : income ? FlowTax.RentalIncome : FlowTax.RentalCost;
        return new(item.Id, item.Name, income ? FlowKind.Income : FlowKind.Bill, item.AccountId, null, amount, item.Schedule,
            // A person's income is most likely a pay. Nothing says that any other rises.
            !income || rental is not null ? Indexation.Inflation : item.PersonId is null ? Indexation.None : Indexation.Wages, 0, tax, rental);
    }

    /// <summary>The dates from the start that someone skipped, or that were paid before it, by item: the opening balances have those already.</summary>
    private async Task<Dictionary<Guid, List<DateOnly>>> SkippedAsync(List<RecurringItemEntity> items, IReadOnlyList<ItemOccurrence> due, DateOnly start, CancellationToken ct)
    {
        if (items.Count == 0) return [];
        var skipped = await db.RecurringExceptions.AsNoTracking().Where(x => x.Kind == ExceptionKind.Skipped && x.Due >= start).Select(x => new { x.ItemId, x.Due }).ToListAsync(ct);
        var paid = due.Where(o => o.Occurrence.Due >= start && (o.Occurrence.InAccountOn < start || o.Occurrence.InOtherOn < start));
        return skipped.Select(x => (x.ItemId, x.Due)).Concat(paid.Select(o => (ItemId: o.Item.Id, o.Occurrence.Due))).Distinct()
            .GroupBy(x => x.ItemId).ToDictionary(g => g.Key, g => g.Select(x => x.Due).Order().ToList());
    }

    /// <summary>A schedule as parts that leave some of its dates out.</summary>
    internal static IReadOnlyList<Schedule> Without(Schedule schedule, IReadOnlyList<DateOnly> dates)
    {
        var parts = new List<Schedule>();
        foreach (var date in dates)
        {
            var before = schedule with { Last = date.AddDays(-1) };
            if (before.CountBetween(DateOnly.MinValue, DateOnly.MaxValue) > 0) parts.Add(before);
            schedule = schedule with { Starting = date.AddDays(1) };
        }

        return [.. parts, schedule];
    }
}
