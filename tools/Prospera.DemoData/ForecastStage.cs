using System.Net;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// Stage 3: what the forecast needs to know. Each detail is entered only where there is none, so that nothing anyone entered is
/// changed, and the loans' rates are first checked against the interest the household was really charged.
/// </summary>
internal sealed class ForecastStage(Ready ready, TextWriter output)
{
    /// <summary>How far the interest charged may be from the rate's: someone may have corrected a transaction by hand.</summary>
    private const int TolerancePercent = 2;

    private const string NewTransfer = ", a new recurring transfer";

    private readonly ProsperaApi api = ready.Api;
    private readonly DateOnly today = ready.Today;
    private readonly List<string> done = [];

    /// <summary>One detail to enter.</summary>
    private sealed record Step(string What, Func<CancellationToken, Task> SendAsync);

    private sealed record Plan(IReadOnlyList<Step> Steps, IReadOnlyList<string> There, IReadOnlyList<string> LeftOut);

    public string Current { get; private set; } = "starting";

    /// <summary>What was entered, for the person to be told when the rest fails.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server has forecasts yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<GetAssumptionsResponse>("/prospera/v1/forecast/assumptions", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <summary>Makes every check, for before an earlier stage writes anything. Refuses with a <see cref="RefusedException"/>.</summary>
    public Task CheckFirstAsync(CancellationToken ct) => PlanAsync(ct);

    /// <summary>
    /// Checks everything and works out what to enter, then enters it. Until the first is entered, anything wrong is a
    /// <see cref="RefusedException"/> and nothing is changed.
    /// </summary>
    /// <returns>What the forecast still lacks that was meant to be entered.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(Options options, CancellationToken ct)
    {
        Current = "looking at what is there";
        var plan = await PlanAsync(ct);
        Preflight.RequireYes(options);

        var safeBefore = await SafeAsync(api, ct);
        foreach (var step in plan.Steps)
        {
            Current = $"entering {step.What}";
            await step.SendAsync(ct);
            done.Add(step.What);
        }

        output.WriteLine($"  {done.Count} forecast details entered{List(done)}");
        output.WriteLine($"  {plan.There.Count} already there and left alone{List(plan.There)}");
        if (plan.LeftOut.Count > 0) output.WriteLine($"  {plan.LeftOut.Count} left out{List(plan.LeftOut)}");

        if (done.Any(d => d.EndsWith(NewTransfer, StringComparison.Ordinal)))
        {
            output.WriteLine($"  Why the new transfers to {AccountNames.Joint}: the contributions alone don't cover the shared costs and savings, and the gap was always");
            output.WriteLine("  covered by sending more when it ran low. A forecast moves nothing by itself, so without a regular amount it would show it overdrawn.");
        }

        Current = "running the forecast";
        var safeAfter = await SafeAsync(api, ct);
        Report.Safe(safeBefore, safeAfter, output);
        return await CheckAsync(ct);
    }

    /// <summary>What each budget has safe to spend.</summary>
    internal static async Task<IReadOnlyDictionary<string, long>> SafeAsync(ProsperaApi api, CancellationToken ct)
    {
        var safe = new Dictionary<string, long>();
        foreach (var budget in (await api.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets", ct)).Budgets)
        {
            safe[budget.PersonId.Length == 0 ? "Joint" : budget.Name] = (await api.GetAsync<SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend", ct)).SafeCents;
        }

        return safe;
    }

    private static string List(IReadOnlyCollection<string> what) => what.Count == 0 ? "" : $":\n    {string.Join("\n    ", what)}";

    private async Task<Plan> PlanAsync(CancellationToken ct)
    {
        var (accounts, first, second) = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForForecast, ct);
        var all = (await api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts", ct)).Accounts;
        var items = (await api.GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring", ct)).Items;
        var designs = BudgetDesign.Recurring(first, second);
        var (steps, there, leftOut) = (new List<Step>(), new List<string>(), new List<string>());

        // Everyone's terms, because an offset account can be on one loan only.
        var terms = new Dictionary<string, AccountTerms>();
        foreach (var account in all.Where(a => a.Kind is not (AccountKind.Transaction or AccountKind.Offset)))
        {
            terms[account.Id] = await api.GetAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms", ct);
        }

        void Terms(AccountKey key, string what, SetAccountTermsRequest request)
        {
            var account = accounts[key];
            // The version is not zero once they are stored, whatever is in them.
            if (terms[account.Id] is { TermsCase: not AccountTerms.TermsOneofCase.None } or { Version: > 0 }) there.Add($"{account.Name}: terms");
            else
            {
                request.AccountId = account.Id;
                steps.Add(new($"{account.Name}: {what}", ct => api.PutAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms", request, ct)));
            }
        }

        async Task LoanAsync(AccountKey key, LoanTerms loan, AccountKey paidFrom, long repaymentCents, int day, AccountKey? offset, bool isFixed)
        {
            var account = accounts[key];
            var request = new Contracts.V1.LoanTerms
            {
                Rates = { loan.Rates.Select(r => new Contracts.V1.RateStep { From = HistoryStage.ToDate(r.From), RateBp = r.BasisPoints }) },
                RepaymentType = loan.InterestOnlyUntil is null ? RepaymentType.PrincipalAndInterest : RepaymentType.InterestOnly,
                TermEnds = HistoryStage.ToDate(loan.TermEnds),
                RepaymentFrequency = Frequency.Monthly,
                FirstRepayment = HistoryStage.ToDate(new Schedule(Frequency.Monthly, new(2026, 1, day)).Between(today, today.AddMonths(2)).First()),
                SetRepaymentCents = repaymentCents,
                PaidFromAccountId = accounts[paidFrom].Id,
                ChargeDay = 1,
            };
            if (loan.InterestOnlyUntil is { } until) request.InterestOnlyUntil = HistoryStage.ToDate(until);
            if (isFixed) request.FixedUntil = HistoryStage.ToDate(loan.TermEnds);
            var elsewhere = offset is { } o && terms.Any(t => t.Key != account.Id && t.Value.Loan?.OffsetAccountIds.Contains(accounts[o].Id) == true);
            if (offset is { } own && !elsewhere) request.OffsetAccountIds.Add(accounts[own].Id);
            var before = steps.Count;
            Terms(key, $"{loan.RateOn(today) / 100m:0.00}%, {(loan.InterestOnlyUntil is null ? $"{Report.Money(repaymentCents)} a month" : "interest only")} to {loan.TermEnds:MMMM yyyy}", new() { Loan = request });
            if (steps.Count == before) return;
            if (elsewhere) leftOut.Add($"{account.Name}: its offset account, which another loan has");
            await RequireOwnInterestAsync(account, loan, offset is { } with ? accounts[with] : null, ct);
        }

        DateOnly Began(AccountKey key) => HistoryStage.FromDate(accounts[key].OpeningDate);
        await LoanAsync(HomeLoan, LoanTerms.Home(Began(HomeLoan)), Joint, ForecastDesign.HomeRepaymentCents, 1, Offset, isFixed: false);
        await LoanAsync(UnitLoan, LoanTerms.Unit(Began(UnitLoan)), Joint, 0, 1, null, isFixed: false);
        await LoanAsync(CarLoan, LoanTerms.Car(Began(CarLoan)), Second, ForecastDesign.CarRepaymentCents, ForecastDesign.CarRepaymentDay, null, isFixed: true);
        Terms(Rainy, $"{LoanTerms.SavingsBasisPoints / 100m:0.00}%", new()
        {
            Savings = new() { Rates = { new Contracts.V1.RateStep { From = HistoryStage.ToDate(Began(Rainy)), RateBp = LoanTerms.SavingsBasisPoints } }, BonusRule = BonusRule.Never },
        });
        Terms(Card, $"paid in full on the {ForecastDesign.CardDueDay}th", new()
        {
            Card = new()
            {
                RateBp = ForecastDesign.CardBasisPoints, StatementDay = ForecastDesign.CardStatementDay, DueDay = ForecastDesign.CardDueDay, PaidInFull = true, PaidFromAccountId = accounts[Joint].Id,
            },
        });
        void Growth(AccountKey key, int rate, int yield = 0) => Terms(key, $"{rate / 100m:0.0#}% a year{(yield > 0 ? $" and {yield / 100m:0.0#}% paid out" : "")}", new()
        {
            Growth = new() { YearlyRateBp = rate, IncomeYieldBp = yield, IncomePaidToAccountId = yield > 0 ? accounts[First].Id : "" },
        });
        Growth(Home, ForecastDesign.HomeGrowth);
        Growth(Unit, ForecastDesign.UnitGrowth);
        Growth(Car, ForecastDesign.CarGrowth);
        Growth(Funds, ForecastDesign.FundsGrowth, ForecastDesign.FundsYield);

        RecurringItem? ItemOf(DemoRecurring design) => items.FirstOrDefault(i => BudgetStage.IsSame(design, i, designs, accounts));
        await PlanPaysAsync();
        await PlanRentalAsync();
        await PlanTaxAsync();
        PlanExtras();
        return new(steps, there, leftOut);

        async Task PlanPaysAsync()
        {
            foreach (var pay in ForecastDesign.Pays)
            {
                var design = designs.Single(d => d.Kind == RecurringKind.Income && d.Account == pay.Into);
                if (ItemOf(design) is not { } item)
                {
                    leftOut.Add($"{design.Name}: it isn't among the recurring items");
                    continue;
                }

                if (await FindAsync<PayDetail>($"/prospera/v1/recurring/{item.Id}/pay", ct) is not null) there.Add($"{item.Name}: pay details");
                else if (item.PersonId.Length == 0) leftOut.Add($"{item.Name}: it doesn't say whose pay it is");
                else if (item.Frequency != design.Frequency || Math.Abs(item.AmountCents - design.Cents) * 20 > design.Cents) leftOut.Add($"{item.Name}: it has been changed, so the pay before tax isn't known");
                else
                {
                    // What arrives is the item's own amount, so the pay goes on as it was.
                    var request = new SetPayDetailRequest { ItemId = item.Id, GrossYearlyCents = pay.GrossYearlyCents, NetPerPayCents = item.AmountCents, SuperAccountId = accounts[pay.Super].Id };
                    steps.Add(new($"{item.Name}: {Report.Money(pay.GrossYearlyCents)} a year before tax, {Report.Money(item.AmountCents)} each pay after it", ct => api.PutAsync<PayDetail>($"/prospera/v1/recurring/{item.Id}/pay", request, ct)));
                }
            }
        }

        async Task PlanRentalAsync()
        {
            RentalDetail? own = null;
            var (takenItems, takenLoans) = (new HashSet<string>(), new HashSet<string>());
            foreach (var property in all.Where(a => a.Kind == AccountKind.Property))
            {
                if (await FindAsync<RentalDetail>($"/prospera/v1/accounts/{property.Id}/rental", ct) is not { } rental) continue;
                if (property.Id == accounts[Unit].Id) own = rental;
                takenItems.UnionWith(rental.ItemIds);
                takenLoans.Add(rental.LoanAccountId);
            }

            var name = accounts[Unit].Name;
            var wanted = designs.Where(ForecastDesign.IsOfRental).Select(d => (Design: d, Item: ItemOf(d))).ToList();
            var missing = wanted.Where(w => w.Item is null || takenItems.Contains(w.Item.Id)).Select(w => w.Design.Name).ToList();
            if (own is not null) there.Add($"{name}: rental details");
            else if (takenLoans.Contains(accounts[UnitLoan].Id)) leftOut.Add($"{name}: rental details, because its loan is on another rental");
            else if (missing.Count == wanted.Count) leftOut.Add($"{name}: rental details, because its rent and costs aren't among the recurring items");
            else
            {
                if (missing.Count > 0) leftOut.Add($"{name}: {string.Join(", ", missing)}, not among the recurring items or on another rental");
                var request = new SetRentalDetailRequest
                {
                    AccountId = accounts[Unit].Id, LoanAccountId = accounts[UnitLoan].Id, CapitalWorksYearlyCents = ForecastDesign.CapitalWorksCents, LossesReduceOtherIncome = true,
                    ItemIds = { wanted.Where(w => !missing.Contains(w.Design.Name)).Select(w => w.Item!.Id).Distinct() },
                };
                steps.Add(new($"{name}: rental with {request.ItemIds.Count} recurring items and {Report.Money(ForecastDesign.CapitalWorksCents)} a year of capital works", ct => api.PutAsync<RentalDetail>($"/prospera/v1/accounts/{request.AccountId}/rental", request, ct)));
            }
        }

        async Task PlanTaxAsync()
        {
            var personId = accounts[First].Owners[0].PersonId;
            var name = ready.People.FirstOrDefault(p => p.Id == personId)?.DisplayName ?? first;
            if ((await api.GetAsync<PersonTax>($"/prospera/v1/people/{personId}/tax", ct)).Version > 0) there.Add($"{name}: deductions");
            else
            {
                steps.Add(new($"{name}: {Report.Money(ForecastDesign.FirstDeductionsCents)} of deductions a year", ct =>
                    api.PutAsync<PersonTax>($"/prospera/v1/people/{personId}/tax", new SetPersonTaxRequest { PersonId = personId, OtherDeductionsYearlyCents = ForecastDesign.FirstDeductionsCents }, ct)));
            }

            var assumptions = (await api.GetAsync<GetAssumptionsResponse>("/prospera/v1/forecast/assumptions", ct)).Assumptions;
            if (assumptions.Version > 0) there.Add("Assumptions");
            else
            {
                (assumptions.SettlementMonth, assumptions.SettlementDay) = (ForecastDesign.SettlementMonth, ForecastDesign.SettlementDay);
                steps.Add(new("Assumptions: tax refunds in August, as they came before, and the rest as they were", ct =>
                    api.PutAsync<Assumptions>("/prospera/v1/forecast/assumptions", new SetAssumptionsRequest { Assumptions = assumptions }, ct)));
            }
        }

        void PlanExtras()
        {
            foreach (var extra in ForecastDesign.Extras(first, second))
            {
                var account = accounts[extra.Account];
                var between = items.Where(i => i.Kind == RecurringKind.Transfer && BudgetStage.IsSame(extra, i, designs, accounts)).ToList();
                var contribution = designs.Single(d => d.Kind == RecurringKind.Transfer && d.Account == extra.Account && d.Other == extra.Other);
                if (between.Count > 1) there.Add($"{string.Join(" and ", between.Select(i => i.Name))}: transfers to {accounts[Joint].Name}");
                else if (between is not [var only] || only.Frequency != contribution.Frequency || Math.Abs(only.AmountCents) != Math.Abs(contribution.Cents)) leftOut.Add($"{extra.Name}: the contribution has been changed");
                else
                {
                    var request = new CreateRecurringItemRequest
                    {
                        Name = extra.Name, Kind = extra.Kind, AccountId = account.Id, OtherAccountId = accounts[Joint].Id, AmountCents = extra.Cents, Frequency = extra.Frequency,
                        FirstDue = HistoryStage.ToDate(extra.Schedule.Between(today.AddDays(1), today.AddMonths(2)).First()), MatchText = extra.Text,
                    };
                    steps.Add(new($"{extra.Name}: {Report.Money(-extra.Cents)} a month to {accounts[Joint].Name}{NewTransfer}", ct => api.PostAsync<RecurringItem>("/prospera/v1/recurring", request, ct)));
                }
            }
        }
    }

    /// <summary>What is stored at an address, or null when nothing is.</summary>
    private async Task<T?> FindAsync<T>(string path, CancellationToken ct) where T : class, IMessage, new()
    {
        try
        {
            return await api.GetAsync<T>(path, ct);
        }
        catch (ApiException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Refuses unless the latest interest a loan was charged is what these terms come to on its balances that month.</summary>
    private async Task RequireOwnInterestAsync(Account account, LoanTerms loan, Account? offset, CancellationToken ct)
    {
        var ids = offset is null ? new[] { account.Id } : [account.Id, offset.Id];
        var transactions = await BudgetStage.TransactionsAsync(api, ids, HistoryStage.FromDate(account.OpeningDate), ct);
        var charged = transactions.Where(t => t.AccountId == account.Id && t.AmountCents < 0 && BudgetStage.Text(t.Description) == "INTEREST CHARGED").MaxBy(t => HistoryStage.FromDate(t.Date));
        if (charged is null) throw new RefusedException($"\"{account.Name}\" has no interest charged, so there is nothing to check its rate against, and nothing was added.");

        long BalanceOn(Account of, DateOnly day) => of.OpeningBalanceCents + transactions.Where(t => t.AccountId == of.Id && HistoryStage.FromDate(t.Date) <= day).Sum(t => t.AmountCents);
        var on = HistoryStage.FromDate(charged.Date);
        var meter = new InterestMeter();
        for (var day = on.AddMonths(-1); day < on; day = day.AddDays(1))
        {
            meter.AccrueDay(-BalanceOn(account, day) - (offset is null ? 0 : Math.Max(0, BalanceOn(offset, day))), loan.RateOn(day));
        }

        var expected = meter.Charge();
        if (Math.Abs(-charged.AmountCents - expected) * 100 > expected * TolerancePercent)
        {
            throw new RefusedException($"\"{account.Name}\" was charged {Report.Money(-charged.AmountCents)} interest on {on:yyyy-MM-dd}, and at {loan.RateOn(on) / 100m:0.00}% it would be {Report.Money(expected)}. "
                + "Its forecast wouldn't carry on from its history, so nothing was added. Enter its terms yourself, then run this again.");
        }
    }

    /// <summary>Runs the forecast, says where it leads, and returns what it lacks for the accounts and pays this stage knows.</summary>
    private async Task<IReadOnlyList<string>> CheckAsync(CancellationToken ct)
    {
        const int years = 5;
        var run = await api.PostAsync<RunForecastResponse>("/prospera/v1/forecast:run", new RunForecastRequest { Years = years }, ct);
        output.WriteLine($"  Net worth {Report.Money(run.Points[0].NetWorthCents)} today, and about {Report.Money(run.Points[^1].NetWorthCents)} in {years} years if nothing changes");
        var overdrawn = run.Warnings.Where(w => w.Kind == ForecastWarningKind.Shortfall).GroupBy(w => w.AccountId).ToList();
        if (overdrawn.Count == 0) output.WriteLine("  No account is overdrawn on the way");
        foreach (var account in overdrawn) output.WriteLine($"  {account.First().Label} is overdrawn from {HistoryStage.FromDate(account.First().Date):yyyy-MM-dd}, by {Report.Money(-account.Min(w => w.Cents))} at most");
        foreach (var gap in run.Gaps.Where(g => g.Kind is not ForecastGapKind.RepaidByTerms)) output.WriteLine($"  Still missing: {gap.Name}. {gap.Message}");

        return [.. done.Where(d => run.Gaps.Any(g => g.Kind is ForecastGapKind.NoTerms or ForecastGapKind.NoPayDetails && d.StartsWith($"{g.Name}: ", StringComparison.Ordinal))).Select(d => $"The forecast doesn't use {d}.")];
    }
}
