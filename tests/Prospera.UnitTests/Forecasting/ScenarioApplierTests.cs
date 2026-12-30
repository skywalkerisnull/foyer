using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// Letters are the sections of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, where the expected values come from.
public class ScenarioApplierTests
{
    private static readonly DateOnly Start = D(2027, 1, 1);
    private static readonly DateOnly YearOn = D(2028, 1, 1);
    private static readonly DateOnly July = D(2027, 7, 1);
    private static readonly Guid One = Id(901);
    private static readonly Guid Two = Id(902);
    private static readonly Guid Salary = Id(50);
    private static readonly Guid Bill = Id(100);
    private static readonly Guid Groceries = Id(200);
    private static readonly Guid Super = Id(7);

    private static readonly LoanTerms Terms = new([new(DateOnly.MinValue, 600)], RepaymentType.PrincipalAndInterest, null, D(2057, 1, 1),
        Monthly(D(2027, 2, 1)), 0, Cash, []);

    private static readonly Plan Mortgage = Of(Start, YearOn, Account(Cash, AccountType.Cash, 100_000_000_00), Account(Loan, AccountType.Loan, -50000000, Terms));

    /// <summary>A pay, a bill on the 31st, groceries and somewhere for super to go.</summary>
    private static readonly Plan Household = Of(Start, D(2028, 12, 31), Account(Cash, AccountType.Cash, 1_000_000_00), Account(Other, AccountType.Savings, 0),
        Account(Super, AccountType.Super, 0)) with
    {
        Pays = [new(Salary, Ann, "Salary", Cash, 11800000, new(Frequency.Fortnightly, D(2027, 1, 7)), 345077, SuperAccount: Super)],
        Flows = [Flow(FlowKind.Bill, 8900, Monthly(D(2027, 1, 31))) with { Index = Indexation.Inflation }],
        Spending = [new(Groceries, "Groceries", Cash, 70000), new(Id(201), "Fuel", Cash, 7000, Indexation.None)],
    };

    private static ForecastResult Run(Plan plan, params Change[] changes)
    {
        var applied = ScenarioApplier.Apply(plan, changes);
        Assert.Empty(applied.LeftOut);
        var result = Forecaster.Run(applied.Plan);
        AssertAddsUp(result);
        return result;
    }

    private static string Refused(Plan plan, params Change[] changes)
    {
        var applied = ScenarioApplier.Apply(plan, changes);
        var left = Assert.Single(applied.LeftOut);
        Assert.Equal(changes[^1].Id, left.ChangeId);
        Forecaster.Run(applied.Plan);
        return left.Reason;
    }

    /// <summary>The events before the date are the baseline's, and those the scenario changed or added carry one of its ids.</summary>
    private static void SameUntil(Plan plan, ForecastResult result, DateOnly date) =>
        Assert.Equal(Forecaster.Run(plan).Events.TakeWhile(e => e.Date < date), result.Events.TakeWhile(e => e.Date < date));

    private static long Owed(ForecastResult result, DateOnly date) => -result.BalanceOn(Loan, date);

    private static long Repaid(ForecastResult result, DateOnly date) => Assert.Single(result.On(date), e => e.Kind == EventKind.Repayment).AmountCents;

    private static void IsJ(ForecastResult result) => Assert.Equal((49385498, 299776), (Owed(result, YearOn), Repaid(result, D(2027, 12, 1))));

    private static void IsL(ForecastResult result) =>
        Assert.Equal((49685055, 299776, 315780), (Owed(result, July), Repaid(result, July), Repaid(result, D(2027, 8, 1))));

    [Fact]
    public void No_changes_leave_the_plan_as_it_was()
    {
        var applied = ScenarioApplier.Apply(Household, []);
        Assert.Same(Household, applied.Plan);
        Assert.Empty(applied.LeftOut);
    }

    [Fact]
    public void L_shifts_in_rates_add_up()
    {
        var result = Run(Mortgage, new ShiftRates(One, RateScope.VariableLoans, July, 50));
        IsL(result);
        SameUntil(Mortgage, result, July);
        Assert.All(result.Events.Where(e => e.Date > July), e => Assert.Equal(One, e.ChangeId));

        IsL(Run(Mortgage, new ShiftRates(One, RateScope.VariableLoans, July, 25), new ShiftRates(Two, RateScope.Both, July, 25)));
    }

    [Fact]
    public void L_a_set_rate_replaces_and_the_last_wins()
    {
        IsL(Run(Mortgage, new SetRate(One, Loan, July, 650)));
        IsL(Run(Mortgage, new SetRate(One, Loan, July, 900), new SetRate(Two, Loan, July, 650)));
        // One from an earlier date replaces a later one too.
        IsL(Run(Mortgage, new SetRate(One, Loan, D(2027, 10, 1), 900), new SetRate(Two, Loan, July, 650)));
    }

    [Fact]
    public void A_set_rate_is_the_rate_asked_for_and_later_shifts_still_move_it()
    {
        IsL(Run(Mortgage, new SetRate(One, Loan, Start, 600), new ShiftRates(Two, RateScope.VariableLoans, July, 50)));
        // A shift already in force on the day is allowed for.
        IsL(Run(Mortgage, new ShiftRates(One, RateScope.VariableLoans, Start, 75), new SetRate(Two, Loan, Start, 600), new ShiftRates(Id(903), RateScope.VariableLoans, July, 50)));
    }

    [Fact]
    public void The_first_rate_still_holds_before_a_new_one()
    {
        var late = Mortgage with { Accounts = [Mortgage.Accounts[0], Account(Loan, AccountType.Loan, -50000000, Terms with { Rates = [new(D(2027, 9, 1), 600)] })] };
        IsL(Run(late, new SetRate(One, Loan, July, 650)));
    }

    [Fact]
    public void A_savings_rate_can_be_set()
    {
        var savings = Of(D(2027, 4, 1), D(2027, 5, 31), Account(Other, AccountType.Savings, 2000000, new SavingsTerms([new(DateOnly.MinValue, 100)])));
        // Section H: $20,000 at 4.75% for 30 days.
        Assert.Equal(7808, Run(savings, new SetRate(One, Other, D(2027, 4, 1), 475)).Amounts(EventKind.InterestEarned).First());
        Assert.Contains("not a loan or savings", Refused(Household, new SetRate(One, Cash, Start, 475)));
    }

    [Fact]
    public void O_a_set_repayment()
    {
        var result = Run(Mortgage, new SetRepayment(One, Loan, Start, 350000, null));
        Assert.Equal(48765877, Owed(result, YearOn));
        SameUntil(Mortgage, Run(Mortgage, new SetRepayment(One, Loan, July, 350000, null)), July);
    }

    [Fact]
    public void B_repaying_fortnightly_begins_on_the_next_repayment_date()
    {
        // B: 780 fortnights at 6.00%. Dates from 1 February to 1 January 2057 are 781, so the minimum isn't quite B's.
        var dates = Run(Mortgage, new SetRepayment(One, Loan, Start, 0, Frequency.Fortnightly)).Events.Where(e => e.Kind == EventKind.Repayment).Select(e => e.Date);
        Assert.Equal([D(2027, 2, 1), D(2027, 2, 15), D(2027, 3, 1)], dates.Take(3));
    }

    [Fact]
    public void P_a_lump_sum()
    {
        var result = Run(Mortgage, new OneOff(One, July, Cash, Loan, 2000000, "Bonus"));
        Assert.Equal(47324237, Owed(result, YearOn));
        Assert.Equal([(EventKind.TransferOut, -2000000L, One, "Bonus"), (EventKind.TransferIn, 2000000L, One, "Bonus")],
            result.On(July).Where(e => e.Source == SourceKind.Flow).Select(e => (e.Kind, e.AmountCents, e.ChangeId!.Value, e.Label)));
        SameUntil(Mortgage, result, July);
    }

    [Fact]
    public void One_off_money_from_outside_or_spent()
    {
        Assert.Equal([5000], Run(Household, new OneOff(One, July, null, Cash, 5000, "Gift")).Events.Where(e => e.ChangeId == One).Select(e => e.AmountCents));
        Assert.Equal([-5000], Run(Household, new OneOff(One, July, Cash, null, 5000, "Holiday")).Events.Where(e => e.ChangeId == One).Select(e => e.AmountCents));
        Refused(Household, new OneOff(One, July, null, null, 5000, "Nothing"));
        Refused(Household, new OneOff(One, July, Cash, Cash, 5000, "Nowhere"));
        Assert.Contains("before the forecast begins", Refused(Household, new OneOff(One, D(2026, 12, 31), null, Cash, 5000, "Gift")));
    }

    [Fact]
    public void M_a_loan_switched_from_interest_only()
    {
        var interestOnly = Mortgage with
        {
            End = D(2028, 3, 1),
            Accounts = [Mortgage.Accounts[0], Account(Loan, AccountType.Loan, -41600000, Terms with { Rates = [new(Start, 640)], Type = RepaymentType.InterestOnly, TermEnds = D(2053, 1, 1) })],
        };

        var result = Run(interestOnly, new SetRepaymentType(One, Loan, D(2028, 1, 2), RepaymentType.PrincipalAndInterest, null));
        Assert.Equal((41600000, 278293), (Owed(result, YearOn), Repaid(result, D(2028, 2, 1))));
        SameUntil(interestOnly, result, D(2028, 1, 2));

        // And one switched to it: the repayment is the interest, so what is owed stays as it was.
        var other = Run(Mortgage, new SetRepaymentType(One, Loan, Start, RepaymentType.InterestOnly, null));
        Assert.Equal((50000000, 254795), (Owed(other, YearOn), Repaid(other, D(2027, 2, 1))));
    }

    [Fact]
    public void Changes_to_a_loan_keep_what_they_do_not_name()
    {
        var applied = ScenarioApplier.Apply(Mortgage, [new SetRepayment(One, Loan, July, 350000, null), new SetRepaymentType(Two, Loan, D(2027, 3, 1), RepaymentType.InterestOnly, July)]);
        var changes = ((LoanTerms)applied.Plan.Accounts[1].Terms!).Changes!;
        Assert.Equal([(D(2027, 3, 1), RepaymentType.InterestOnly, 0L), (July, RepaymentType.InterestOnly, 350000L)], changes.Select(c => (c.From, c.Type, c.SetRepaymentCents)));
    }

    [Fact]
    public void Refinancing_sets_the_rate_and_term_and_costs_money()
    {
        // A fixed loan that a general rise has passed by, refinanced at L's rate for J's term.
        var plan = Mortgage with { Accounts = [Mortgage.Accounts[0], Account(Loan, AccountType.Loan, -50000000, Terms with { FixedUntil = D(2030, 1, 1) })] };
        var result = Run(plan, new ShiftRates(One, RateScope.VariableLoans, D(2027, 3, 1), 100), new Refinance(Two, Loan, July, 650, D(2057, 1, 1), 65000, Cash));

        IsL(result);
        Assert.Equal(-65000, Assert.Single(result.On(July), e => e.Kind == EventKind.BillOut && e.ChangeId == Two).AmountCents);
        SameUntil(plan, result, July);
        Refused(plan, new Refinance(Two, Loan, July, 650, July, 0, Cash));
    }

    [Fact]
    public void A_changed_bill_keeps_its_dates()
    {
        var result = Run(Household, new ChangeFlow(One, Bill, D(2027, 2, 20), 10000, null));
        var bills = result.Events.Where(e => e.Kind == EventKind.BillOut).ToList();

        // From the 31st, so February's is on the 28th and March's on the 31st again. It is $100 as at the change, so it steps in July.
        Assert.Equal([(D(2027, 1, 31), -8900L, null), (D(2027, 2, 28), -10000L, One), (D(2027, 3, 31), -10000L, (Guid?)One)], bills.Take(3).Select(e => (e.Date, e.AmountCents, e.ChangeId)));
        Assert.Equal(-10250, bills.First(e => e.Date == D(2027, 7, 31)).AmountCents);
        Assert.Equal([Bill], bills.Select(e => e.SourceId).Distinct());
        SameUntil(Household, result, D(2027, 2, 20));
    }

    [Fact]
    public void Percentages_stack_and_keep_the_growth()
    {
        var changed = ScenarioApplier.Apply(Household, [new ChangeFlow(One, Bill, D(2027, 8, 1), null, 5000), new ChangeFlow(Two, Bill, D(2027, 8, 1), null, 5000)]).Plan;
        Assert.Equal([8900, 2225], changed.Flows.Select(f => f.AmountCents));
        // 2225 with July 2027's 2.5%, though the change is from August.
        Assert.Equal(-2281, Forecaster.Run(changed).On(D(2027, 8, 31)).Single(e => e.Kind == EventKind.BillOut).AmountCents);
    }

    [Fact]
    public void Two_changes_to_a_bill_and_then_one_before_both()
    {
        var plan = ScenarioApplier.Apply(Household, [new ChangeFlow(One, Bill, July, 200, null), new ChangeFlow(Two, Bill, D(2027, 3, 1), 150, null)]).Plan;
        Assert.Equal([8900L, 150, 150], plan.Flows.Select(f => f.AmountCents));
        Assert.Equal(24, plan.Flows.Sum(f => f.Schedule.CountBetween(plan.Start, plan.End)));
    }

    [Fact]
    public void An_ended_bill_stops_and_cannot_be_changed_later()
    {
        var end = new EndFlow(One, Bill, D(2027, 3, 31));
        Assert.Equal([D(2027, 1, 31), D(2027, 2, 28)], Run(Household, end).Events.Where(e => e.Kind == EventKind.BillOut).Select(e => e.Date));
        Assert.Contains("ended", Refused(Household, end, new ChangeFlow(Two, Bill, July, 100, null)));
        Assert.Empty(ScenarioApplier.Apply(Household, [new EndFlow(One, Bill, Start)]).Plan.Flows);
    }

    [Fact]
    public void An_added_flow_and_pay_keep_their_ids_for_later_changes()
    {
        var flow = Flow(FlowKind.Bill, 1000, Monthly(D(2027, 6, 1)), id: 300) with { Index = Indexation.Inflation };
        var pay = new Pay(Id(51), Ben, "Second job", Cash, 2600000, new(Frequency.Fortnightly, D(2027, 7, 1)), 90000);
        var result = Run(Household, new AddFlow(One, flow), new ChangeFlow(Two, flow.Id, D(2027, 8, 1), 2000, null), new AddPay(One, pay), new ChangePay(Two, pay.Id, D(2027, 7, 20), null, null, 5000));

        Assert.Equal([(-1000L, One), (-1025L, One), (-2000L, Two)], result.Events.Where(e => e.SourceId == flow.Id).Take(3).Select(e => (e.AmountCents, e.ChangeId!.Value)));
        // Half is $500 a fortnight, too little for tax, less half of the $84.92 that the payslip takes beyond the estimate at full pay.
        Assert.Equal([(90000L, One), (90000L, One), (45754L, Two)], result.Events.Where(e => e.SourceId == pay.Id).Take(3).Select(e => (e.AmountCents, e.ChangeId!.Value)));
        Assert.Contains("already", Refused(Household, new AddFlow(One, flow), new AddFlow(Two, flow)));
        Assert.Contains("already", Refused(Household, new AddPay(One, pay), new AddPay(Two, pay)));
    }

    [Fact]
    public void Spending_changes_between_two_dates()
    {
        // A Monday to a Sunday, so that a week is whole.
        var (from, to) = (D(2027, 3, 1), D(2027, 3, 14));
        var result = Run(Household, new ChangeSpending(One, Groceries, from, to, 14000, null));
        var spent = result.Events.Where(e => e.SourceId == Groceries).ToList();
        Assert.Equal(-28000, spent.Where(e => e.ChangeId == One).Sum(e => e.AmountCents));
        Assert.Equal((from, to), (spent.First(e => e.ChangeId == One).Date, spent.Last(e => e.ChangeId == One).Date));
        Assert.Equal(-70000, spent.Where(e => e.Date > to && e.Date <= to.AddDays(7)).Sum(e => e.AmountCents));
        Assert.Equal(result.Plan.Start.DayNumber, spent[0].Date.DayNumber);
        Assert.Equal(spent.Count, spent.Select(e => e.Date).Distinct().Count());
        // Growth after the change is what it was: 70000 with July's 2.5%.
        Assert.Equal(-71750, spent.Where(e => e.Date >= D(2027, 7, 5) && e.Date <= D(2027, 7, 11)).Sum(e => e.AmountCents));
    }

    [Fact]
    public void All_spending_changes_by_a_percentage()
    {
        var plan = ScenarioApplier.Apply(Household, [new ChangeSpending(One, null, July, null, null, 9000)]).Plan;
        Assert.Equal([(70000L, null), (63000L, One), (7000L, null), (6300L, (Guid?)One)], plan.Spending.Select(s => (s.WeeklyCents, s.ChangeId)));
        Refused(Household, new ChangeSpending(One, null, July, null, 100, null));
        Refused(Household, new ChangeSpending(One, Groceries, July, Start, 100, null));
    }

    [Fact]
    public void Y_a_new_salary_is_as_at_its_date()
    {
        var result = Run(Household, new ChangePay(One, Salary, July, null, 13000000, null));
        var paid = result.On(D(2027, 7, 8)).Where(e => e.Source == SourceKind.Pay).ToList();

        // $130,000 that day, not wage growth more: 12% of 500000 goes to super.
        Assert.Equal([(EventKind.PayIn, 377492L), (EventKind.SuperContribution, 60000L), (EventKind.ContributionsTax, -9000L)], paid.Select(e => (e.Kind, e.AmountCents)));
        Assert.All(paid, e => Assert.Equal((One, Salary), (e.ChangeId!.Value, e.SourceId)));
        // A year later it has grown once: 3% on 60000.
        Assert.Equal(61800, result.On(D(2028, 7, 6)).Single(e => e.Kind == EventKind.SuperContribution).AmountCents);
        SameUntil(Household, result, July);
    }

    [Fact]
    public void Leave_without_pay_and_back_with_the_growth_intact()
    {
        var (from, to) = (D(2027, 3, 1), D(2027, 8, 31));
        var (baseline, result) = (Forecaster.Run(Household), Run(Household, new ChangePay(One, Salary, from, to, null, 0)));

        Assert.DoesNotContain(result.Events, e => e.Source == SourceKind.Pay && e.Date >= from && e.Date <= to);
        Assert.Equal(baseline.Events.Where(e => e.Source == SourceKind.Pay && (e.Date < from || e.Date > to)).Select(e => (e.Date, e.Kind, e.AmountCents, e.ChangeId)),
            result.Events.Where(e => e.Source == SourceKind.Pay).Select(e => (e.Date, e.Kind, e.AmountCents, e.ChangeId)));
        Assert.Equal(355429, result.Amounts(EventKind.PayIn).SkipWhile(c => c == 345077).First());
        // One employer in one tax year: the guarantee's base counts all of a split pay together.
        Assert.Single(result.TaxYears.Single(y => y.EndsIn == 2028).Lines, l => l.Kind == TaxLineKind.Pay);
    }

    [Fact]
    public void A_car_and_its_loan()
    {
        var on = D(2027, 2, 1);
        var car = new BuyCar(One, on, "Car", 4200000, 700000, Other, 850, 60, Frequency.Monthly, Cash, 1500, AnnOnly);
        var plan = Household with { End = D(2032, 3, 1), Accounts = [.. Household.Accounts.Select(a => a.Id == Other ? a with { OpeningCents = 800000 } : a)] };
        var result = Run(plan, new ShiftRates(Two, RateScope.VariableLoans, D(2027, 6, 1), 100), car);
        var (vehicle, loan) = (result.Plan.Accounts.Single(a => a.Type == AccountType.Vehicle).Id, result.Plan.Accounts.Single(a => a.Type == AccountType.Loan).Id);

        Assert.Equal((0, 4200000, -3500000, 100000), (result.BalanceOn(vehicle, on.AddDays(-1)), result.BalanceOn(vehicle, on), result.BalanceOn(loan, on), result.BalanceOn(Other, on)));
        var repayments = result.Events.Where(e => e.Kind == EventKind.Repayment).ToList();
        Assert.Equal((D(2027, 3, 1), 71808L, 60), (repayments[0].Date, repayments[0].AmountCents, repayments.Count));
        Assert.Equal((71808, 0), (repayments[^2].AmountCents, result.BalanceOn(loan, D(2032, 2, 1))));
        Assert.All(result.Events.Where(e => e.AccountId == vehicle || e.AccountId == loan), e => Assert.Equal(One, e.ChangeId));
        SameUntil(plan, result, on);

        Assert.Contains("already", Refused(plan, car, car));
        Assert.Contains("deposit is more", Refused(plan, car with { DepositCents = 4200001 }));
        // Paid for outright, there is no loan.
        Assert.DoesNotContain(ScenarioApplier.Apply(plan, [car with { DepositCents = 4200000 }]).Plan.Accounts, a => a.Type == AccountType.Loan);
    }

    [Theory]
    [InlineData(1, 200_000)]    // $800,000.00 at 3% is $2,000.00 for a month: all of it from the 1st,
    [InlineData(16, 103_226)]   // 16 of its 31 days from the 16th,
    [InlineData(31, 6_452)]     // and one of them on the 31st.
    public void The_month_it_is_bought_in_has_growth_for_the_days_it_is_owned(int day, long growth)
    {
        var home = new BuyProperty(One, D(2027, 1, day), "Home", 80000000, 80000000, Cash, 0, 600, 30, RepaymentType.PrincipalAndInterest, 0, Cash, Halves, false, 0, 0, 0, false, 300);
        var result = Run(Household with { Start = D(2027, 1, 1) }, home);

        Assert.Equal([growth, Rates.GrowMonth(80_000_000 + growth, 300)], result.Events.Where(e => e.Kind == EventKind.Growth && e.ChangeId == One).Take(2).Select(e => e.AmountCents));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_investment_property(bool newBuild)
    {
        var bought = new BuyProperty(One, July, "Unit", 52000000, 10400000, Cash, 2000000, 640, 30, RepaymentType.InterestOnly, 5, Cash, Halves, true, 56000, 920000, 520000, newBuild, 300);
        var result = Run(Mortgage with { End = D(2028, 7, 31) }, new ShiftRates(Two, RateScope.VariableLoans, Start, 25), bought);

        var rental = Assert.Single(result.Plan.Rentals);
        Assert.Equal((newBuild, (DateOnly?)July, 520000L), (rental.LossesReduceOtherIncome, rental.From, rental.CapitalWorksYearlyCents));
        Assert.Equal((52000000, -41600000), (result.BalanceOn(rental.PropertyAccount, July), result.BalanceOn(rental.LoanAccount!.Value, July)));
        Assert.Equal(-2000000, result.On(July, Cash).Single(e => e.Kind == EventKind.BillOut).AmountCents);
        // At the 6.40% asked for, whatever has shifted since: section M's charge for the 31 days of July.
        Assert.Equal(-226122, result.On(D(2027, 8, 1), rental.LoanAccount).Single(e => e.Kind == EventKind.InterestCharged).AmountCents);

        // Rent weekly from 8 July 2027 to 29 June 2028 (52), costs monthly from 1 August to 1 June (11), the interest charged and a year's capital works, shared equally.
        var year = result.TaxYears.Where(y => y.EndsIn == 2028).ToList();
        var interest = result.Events.Where(e => e.AccountId == rental.LoanAccount && e.Kind == EventKind.InterestCharged && e.Date <= D(2028, 6, 30)).Sum(e => e.AmountCents);
        Assert.Equal((52 * 56000) - (11 * 76667) + interest - 520000, year.Sum(y => y.Lines.Single(l => l.Kind == TaxLineKind.NetRent).Cents));
        Assert.Equal(!newBuild, year[0].Lines.Any(l => l.Kind == TaxLineKind.RentalLossCarried));
    }

    [Fact]
    public void A_home_has_no_rental()
    {
        var home = new BuyProperty(One, July, "Home", 80000000, 30000000, Cash, 0, 600, 30, RepaymentType.PrincipalAndInterest, 0, Cash, Halves, false, 0, 600000, 0, false, 300);
        var result = Run(Household with { Accounts = [.. Household.Accounts.Select(a => a.Id == Cash ? a with { OpeningCents = 50000000 } : a)] }, home);

        Assert.Empty(result.Plan.Rentals);
        Assert.Equal(299776, result.Amounts(EventKind.Repayment).First());
        Assert.All(result.Plan.Flows, f => Assert.Equal((FlowTax.None, (Guid?)null), (f.Tax, f.RentalId)));
        Assert.Equal(-50000, result.On(D(2027, 8, 1)).Single(e => e.Kind == EventKind.BillOut && e.ChangeId == One).AmountCents);
    }

    [Fact]
    public void Assumptions_are_set()
    {
        var plan = Household with { Accounts = [.. Household.Accounts, Account(Id(8), AccountType.Property, 94800000, new GrowthTerms(500)), Account(Id(9), AccountType.Vehicle, 3100000, new GrowthTerms(0))] };
        var result = Run(plan with { End = D(2027, 12, 31) }, new SetAssumption(One, AssumptionKey.PropertyGrowth, 300), new SetAssumption(Two, AssumptionKey.VehicleGrowth, -1500),
            new SetAssumption(Id(903), AssumptionKey.Inflation, 0), new SetAssumption(Id(904), AssumptionKey.WageGrowth, 0));

        // "Growth": twelve months of each.
        Assert.Equal((97683433, 2665673), (result.BalanceOn(Id(8), D(2027, 12, 31)), result.BalanceOn(Id(9), D(2027, 12, 31))));
        Assert.All(result.Amounts(EventKind.BillOut), cents => Assert.Equal(-8900, cents));
        Assert.All(result.Amounts(EventKind.PayIn), cents => Assert.Equal(345077, cents));
        Assert.Equal([One], result.Events.Where(e => e.AccountId == Id(8)).Select(e => e.ChangeId!.Value).Distinct());
    }

    [Fact]
    public void What_does_not_exist_is_left_out_with_a_reason_and_nothing_throws()
    {
        var missing = Id(999);
        Change[] changes =
        [
            new SetRate(One, missing, July, 500), new SetRepayment(One, missing, July, 500, null), new SetRepayment(One, Cash, July, 500, null),
            new SetRepaymentType(One, missing, July, RepaymentType.InterestOnly, null), new Refinance(One, missing, July, 500, YearOn, 0, Cash),
            new OneOff(One, July, missing, null, 500, "x"), new OneOff(One, July, null, missing, 500, "x"),
            new AddFlow(One, Flow(FlowKind.Bill, 1, Once(July), missing)), new AddFlow(One, Flow(FlowKind.Transfer, 1, Once(July), to: missing)),
            new AddFlow(One, Flow(FlowKind.Bill, 1, Once(July)) with { Tax = FlowTax.RentalCost, RentalId = missing }),
            new ChangeFlow(One, missing, July, 1, null), new EndFlow(One, missing, July), new ChangeSpending(One, missing, July, null, 1, null),
            new ChangePay(One, missing, July, null, 1, null), new AddPay(One, new(Id(51), missing, "x", Cash, 1, Monthly(July), null)),
            new AddPay(One, new(Id(51), Ann, "x", missing, 1, Monthly(July), null)),
            new BuyCar(One, July, "x", 100, 10, missing, 1, 12, Frequency.Monthly, Cash, 0, AnnOnly), new BuyCar(One, July, "x", 100, 10, Cash, 1, 12, Frequency.Monthly, missing, 0, AnnOnly),
            // Those that make no sense.
            new ChangeFlow(One, Bill, July, null, null), new ChangeFlow(One, Bill, July, -1, null), new ChangePay(One, Salary, July, null, null, null),
            new ChangePay(One, Salary, July, Start, 1, null), new BuyCar(One, July, "x", 100, 10, Cash, 1, int.MaxValue, Frequency.Monthly, Cash, 0, AnnOnly),
            new ChangeFlow(One, Bill, July, null, int.MaxValue),
        ];

        var applied = ScenarioApplier.Apply(Household, changes);
        // Only the last can be made: it is large, and not too large.
        Assert.Equal(changes.Length - 1, applied.LeftOut.Count);
        Assert.All(applied.LeftOut, l => Assert.EndsWith(".", l.Reason));
        Forecaster.Run(applied.Plan);
    }

    [Fact]
    public void Changes_together_are_the_same_as_one_after_another()
    {
        Change a = new ChangePay(One, Salary, D(2027, 3, 1), D(2027, 8, 31), null, 5000);
        Change b = new ChangePay(Two, Salary, July, null, 13000000, null);

        var together = Run(Household, a, b);
        var after = Run(ScenarioApplier.Apply(Household, [a]).Plan, b);

        Assert.Equal(together.Events, after.Events);
        // The new salary at half pay until the leave ends, taxed as $65,000 a year, then in full.
        Assert.Equal([207588L, 377492L], together.Events.Where(e => e.Kind == EventKind.PayIn && e.ChangeId == Two).Select(e => e.AmountCents).Distinct().Take(2));
    }

    [Fact]
    public void Parts_of_a_change_have_ids_that_do_not_vary()
    {
        Assert.Equal(ScenarioApplier.Part(One, "loan"), ScenarioApplier.Part(One, "loan"));
        Assert.Equal(6, new[] { ScenarioApplier.Part(One, "loan"), ScenarioApplier.Part(One, "bought"), ScenarioApplier.Part(One, "rent"), ScenarioApplier.Part(One, "rental"), ScenarioApplier.Part(Two, "loan"), One }.Distinct().Count());
    }

    [Fact]
    public void A_growth_assumption_holds_for_what_is_bought_whichever_comes_first()
    {
        var plan = Of(Start, D(2027, 12, 31), Account(Cash, AccountType.Cash, 10000000));
        var buy = new BuyCar(One, Start, "Wagon", 4000000, 4000000, Cash, 0, 12, Frequency.Monthly, Cash, 1500, AnnOnly);
        var assume = new SetAssumption(Two, AssumptionKey.VehicleGrowth, -1000);

        // $40,000 less a twelfth of 10% at each of twelve month ends, each rounded to a cent. At the car's own 15% it would be $34,395.80.
        foreach (var changes in new Change[][] { [buy, assume], [assume, buy] })
            Assert.Equal(3617834, Run(plan, changes).BalanceOn(ScenarioApplier.Part(One, "bought"), D(2027, 12, 31)));
    }

    [Theory]
    // On a salary of $118,000 all of it is taxed at 30%, and 2% for Medicare.
    [InlineData(1000000, 0, 680000, 0)]
    // $17,000 of it at 30% and $3,000 at 37%, above $135,000, and 2% for Medicare on it all: $6,610. The standard deduction,
    // claimed in the return, then takes $1,000 out of the 37%.
    [InlineData(2000000, 0, 1339000, -7000)]
    // $2,000 goes to super before tax. The other $8,000 less 32%.
    [InlineData(1000000, 200000, 544000, 0)]
    public void A_bonus_is_paid_once_after_the_tax_it_adds(long bonus, long sacrificed, long arrives, long settledLater)
    {
        var pay = new Pay(Id(51), Ann, "Bonus", Cash, bonus, Once(D(2027, 3, 15)), null, sacrificed, Super);
        // 13 pays before the start and 13 after it make a whole year.
        var salary = Household.Pays[0] with { NetPerPayCents = null };
        var estimated = Household with { Pays = [salary], RunBack = new([new(salary, 13, false)], []) };

        var (before, after) = (Run(estimated), Run(estimated, new AddPay(One, pay)));

        var paid = after.Events.Where(e => e.SourceId == pay.Id).ToList();
        // The employer adds 12%, and the fund takes 15% of all that goes in.
        var guarantee = bonus * 12 / 100;
        long[] amounts = [arrives, guarantee, sacrificed, -(guarantee + sacrificed) * 15 / 100];
        Assert.Equal(amounts.Where(a => a != 0), paid.Select(e => e.AmountCents));
        Assert.All(paid, e => Assert.Equal(D(2027, 3, 15), e.Date));
        // What was taken from it is the tax it adds to the year, so nothing more is settled for it.
        var (year, with) = (before.TaxYears.First(y => y.PersonId == Ann), after.TaxYears.First(y => y.PersonId == Ann));
        Assert.Equal(bonus - sacrificed - arrives, with.WithheldCents - year.WithheldCents);
        Assert.Equal(settledLater, with.SettledCents - year.SettledCents);
    }

    [Fact]
    public void A_bonus_of_someone_without_a_job_is_under_the_threshold_and_one_in_the_past_is_left_out()
    {
        var pay = new Pay(Id(51), Ben, "Bonus", Cash, 1000000, Once(D(2027, 3, 15)), null);
        Assert.Equal(1000000, Assert.Single(Run(Household, new AddPay(One, pay)).Events, e => e.SourceId == pay.Id).AmountCents);
        Assert.Contains("before the forecast begins", Refused(Household, new AddPay(One, pay with { Schedule = Once(D(2026, 12, 31)) })));
    }

    [Fact]
    public void Whatever_a_change_adds_can_be_found_again_in_a_copy()
    {
        Change[] adding =
        [
            new OneOff(One, July, Cash, null, 1, "Trip"), new BuyCar(Two, July, "Wagon", 3, 1, Cash, 700, 12, Frequency.Monthly, Cash, 1500, AnnOnly), new Refinance(Id(903), Loan, July, 650, D(2057, 1, 1), 1, Cash),
            new BuyProperty(Id(904), July, "Unit", 3, 1, Cash, 1, 650, 30, RepaymentType.PrincipalAndInterest, 0, Cash, AnnOnly, true, 1, 12, 1, false, 400),
        ];
        var plan = ScenarioApplier.Apply(Mortgage, adding).Plan;
        var known = adding.SelectMany(c => ScenarioApplier.Parts.Select(p => ScenarioApplier.Part(c.Id, p))).ToHashSet();

        var added = plan.Accounts.Select(a => a.Id).Concat(plan.Flows.Select(f => f.Id)).Concat(plan.Rentals.Select(r => r.Id)).Except(Mortgage.Accounts.Select(a => a.Id)).ToList();

        // The trip 1, the car 4, refinancing 1, the unit 8.
        Assert.Equal(14, added.Count);
        Assert.All(added, id => Assert.Contains(id, known));
        Assert.Throws<ArgumentException>(() => ScenarioApplier.Part(One, "something else"));
    }
}
