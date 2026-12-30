using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// Expected values come from sections AA to EE of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, unless a test says otherwise.
public class ReviewFindingsTests
{
    private static readonly Guid Card = Id(5);
    private static readonly Guid One = Id(901);
    private static readonly Guid Two = Id(902);
    private static readonly DateOnly July = D(2027, 7, 1);

    private static readonly LoanTerms Terms = new([new(DateOnly.MinValue, 600)], RepaymentType.PrincipalAndInterest, null, D(2057, 1, 1),
        Monthly(D(2027, 2, 1)), 0, Cash, []);

    private static ForecastResult Run(Plan plan)
    {
        var result = Forecaster.Run(plan);
        AssertAddsUp(result);
        AssertCashTies(result);
        return result;
    }

    /// <summary>For every point: the change in cash is money in less money out, one-off moves and the rise in card debt.</summary>
    private static void AssertCashTies(ForecastResult result)
    {
        long Held(MonthPoint point, Func<AccountType, bool> type) => result.Plan.Accounts.Where(a => type(a.Type)).Sum(a => point.Balances[a.Id]);
        static bool IsCash(AccountType type) => type is AccountType.Cash or AccountType.Offset or AccountType.Savings;

        var months = MonthSeries.From(result);
        foreach (var (before, now) in months.Zip(months.Skip(1)))
        {
            var cardDebt = -Held(now, t => t == AccountType.Card) + Held(before, t => t == AccountType.Card);
            Assert.Equal(Held(now, IsCash) - Held(before, IsCash), now.MoneyInCents - now.MoneyOutCents + now.OneOffCents + cardDebt);
        }
    }

    private static Plan LoanFrom(DateOnly start, DateOnly end, LoanTerms? terms = null, params PlanAccount[] more) =>
        Of(start, end, [Account(Cash, AccountType.Cash, 1_000_000_00), Account(Loan, AccountType.Loan, -50000000, terms ?? Terms), .. more]);

    private static long FirstCharge(ForecastResult result) => -result.Amounts(EventKind.InterestCharged).First();

    // 1. Money in and out.

    [Fact]
    public void CC_money_in_and_out()
    {
        var (loan, shares, car, carLoan) = (Terms with { Repayments = Monthly(D(2027, 3, 1)), TermEnds = D(2057, 2, 1) }, Id(6), Id(7), Id(8));
        var plan = Of(D(2027, 3, 1), D(2027, 3, 31), Account(Cash, AccountType.Cash, 1000000), Account(Loan, AccountType.Loan, -50000000, loan),
            Account(Card, AccountType.Card, -300000, new CardTerms(2099, 20, 14, false, 20000, Cash)), Account(Other, AccountType.Offset, 0),
            Account(shares, AccountType.Shares, 0), Account(car, AccountType.Vehicle, 0), Account(carLoan, AccountType.OtherDebt, 0)) with
        {
            Flows =
            [
                Flow(FlowKind.Income, 600000, Monthly(D(2027, 3, 3)), id: 101),
                Flow(FlowKind.Bill, 90000, Monthly(D(2027, 3, 5)), id: 102),
                Flow(FlowKind.Bill, 50000, Once(D(2027, 3, 15)), Card, id: 103),
                Flow(FlowKind.Income, 6000, Once(D(2027, 3, 25)), Card, id: 104),
                Flow(FlowKind.Transfer, 25000, Monthly(D(2027, 3, 9)), to: shares, id: 105),
                Flow(FlowKind.Transfer, 500000, Once(D(2027, 3, 10)), carLoan, Cash, 106),
                Flow(FlowKind.Transfer, 700000, Once(D(2027, 3, 10)), to: car, id: 107),
                Flow(FlowKind.Transfer, 30000, Monthly(D(2027, 3, 11)), to: Other, id: 108),   // between cash accounts: neither
            ],
        };

        var month = MonthSeries.From(Run(plan))[^1];

        Assert.Equal((600000, 463681, -200000), (month.MoneyInCents, month.MoneyOutCents, month.OneOffCents));
        Assert.Equal(1000000 - 34776, month.Balances[Cash] + month.Balances[Other]);
        Assert.Equal(4905, month.InterestChargedCents);   // only the card's: the loan's first charge is on the start, and nothing waits then
    }

    [Fact]
    public void A_reinvested_dividend_is_not_money_in()
    {
        ForecastResult To(Guid? account) => Run(Of(D(2027, 3, 1), D(2027, 3, 31), Account(Cash, AccountType.Cash, 0),
            Account(Other, AccountType.Shares, 4200000, new GrowthTerms(0, 400, account))));

        Assert.Equal((0, 84000), (MonthSeries.From(To(null))[^1].MoneyInCents, MonthSeries.From(To(Cash))[^1].MoneyInCents));
    }

    // 2. A set rate and general shifts.

    [Fact]
    public void BB_a_set_rate_is_exact_whatever_the_order()
    {
        var plan = LoanFrom(D(2027, 1, 1), D(2027, 11, 1));
        Change set = new SetRate(One, Loan, July, 650);
        Change early = new ShiftRates(Two, RateScope.VariableLoans, D(2027, 3, 1), 75);
        Change sameDay = new ShiftRates(Id(903), RateScope.Both, July, 40);
        Change later = new ShiftRates(Id(904), RateScope.VariableLoans, D(2027, 10, 1), 25);

        Change[][] orders = [[set, early, sameDay, later], [later, sameDay, early, set], [early, set, later, sameDay], [sameDay, later, set, early]];
        foreach (var order in orders)
        {
            var applied = ScenarioApplier.Apply(plan, order);
            Assert.Empty(applied.LeftOut);
            var result = Run(applied.Plan);
            Assert.Equal([315956, 315956, 324136], new[] { 8, 10, 11 }.Select(m => result.On(D(2027, m, 1)).Single(e => e.Kind == EventKind.Repayment).AmountCents));
            Assert.Equal(-49538841, result.BalanceOn(Loan, D(2027, 11, 1)));
        }
    }

    [Fact]
    public void BB_a_savings_rate_too()
    {
        // Section H: $20,000 at 4.75% for the 30 days of April.
        var plan = Of(D(2027, 4, 1), D(2027, 4, 30), Account(Other, AccountType.Savings, 2000000, new SavingsTerms([new(DateOnly.MinValue, 100)])));
        Change set = new SetRate(One, Other, D(2027, 4, 1), 475);
        Change shift = new ShiftRates(Two, RateScope.Savings, D(2027, 4, 1), 25);

        Assert.Equal([7808], Run(ScenarioApplier.Apply(plan, [set, shift]).Plan).Amounts(EventKind.InterestEarned));
        Assert.Equal([7808], Run(ScenarioApplier.Apply(plan, [shift, set]).Plan).Amounts(EventKind.InterestEarned));
    }

    // 3. One offset account, one loan.

    [Fact]
    public void An_offset_account_is_one_loans_only()
    {
        var both = LoanFrom(D(2027, 1, 1), D(2027, 2, 1), Terms with { Offsets = [Other] }, Account(Other, AccountType.Offset, 100),
            Account(Id(9), AccountType.Loan, -100, Terms with { Offsets = [Other] }));

        Assert.Contains("'Offset 3' is an offset account of both 'Loan 2' and 'Loan 9'", Assert.Throws<ArgumentException>(() => Forecaster.Run(both)).Message);
        Assert.Contains("listed twice", Assert.Throws<ArgumentException>(() => Forecaster.Run(
            LoanFrom(D(2027, 1, 1), D(2027, 2, 1), Terms with { Offsets = [Other, Other] }, Account(Other, AccountType.Offset, 100)))).Message);
    }

    // 4. Interest from before the start.

    [Theory]
    [InlineData(15)]
    [InlineData(1)]    // the charge day itself: nothing waits, and the month to come is whole
    [InlineData(31)]
    public void AA_a_loan_is_charged_for_the_days_before_the_start(int startDay)
    {
        var (start, end) = (D(2027, 1, startDay), D(2027, 2, 1));

        Assert.Equal(254795, FirstCharge(Run(LoanFrom(start, end))));
        Assert.Equal(234411, FirstCharge(Run(LoanFrom(start, end, Terms with { Offsets = [Other] }, Account(Other, AccountType.Offset, 4000000)))));
    }

    [Fact]
    public void AA_a_start_on_the_charge_day_charges_nothing_that_day() =>
        Assert.Equal([D(2027, 2, 1)], Run(LoanFrom(D(2027, 1, 1), D(2027, 2, 1))).Events.Where(e => e.Kind == EventKind.InterestCharged).Select(e => e.Date));

    [Fact]
    public void AA_a_card_that_carries_a_balance()
    {
        var plan = Of(D(2027, 12, 1), D(2027, 12, 20), Account(Cash, AccountType.Cash, 0), Account(Card, AccountType.Card, -300000, new CardTerms(2099, 20, 25, false, 0, Cash)));

        Assert.Equal([-5176], Run(plan).Amounts(EventKind.InterestCharged));
        Assert.Empty(Run(plan with { Accounts = [plan.Accounts[0], Account(Card, AccountType.Card, -300000, new CardTerms(2099, 20, 25, true, 0, Cash))] }).Events);
    }

    [Theory]
    [InlineData(1, 7808)]
    [InlineData(20, 7808)]
    [InlineData(30, 260)]    // the day it is paid: that day's only
    public void AA_savings(int startDay, long expected)
    {
        var plan = Of(D(2027, 4, startDay), D(2027, 4, 30), Account(Other, AccountType.Savings, 2000000, new SavingsTerms([new(DateOnly.MinValue, 50)], 425, BonusRule.Always)));

        Assert.Equal([expected], Run(plan).Amounts(EventKind.InterestEarned));
    }

    [Fact]
    public void AA_a_loan_drawn_after_the_start_has_nothing_waiting()
    {
        var plan = LoanFrom(D(2027, 1, 15), D(2027, 3, 1)) with { Flows = [Flow(FlowKind.Transfer, 50000000, Once(D(2027, 2, 1)), Loan, Cash)] };
        plan = plan with { Accounts = [plan.Accounts[0], plan.Accounts[1] with { OpeningCents = 0 }] };

        Assert.Equal([D(2027, 3, 1)], Run(plan).Events.Where(e => e.Kind == EventKind.InterestCharged).Select(e => e.Date));
    }

    [Theory]
    [InlineData("2026-12-25", 41600000, 1334847, 6)]    // the six charges from July to December; the run makes the six from January
    [InlineData("2027-07-01", 41818827, 218827, 11)]    // June's, charged that day in the new year and still owed; the run makes the other eleven
    public void AA_the_tax_year_counts_each_charge_once(string from, long owed, long before, int charges)
    {
        var start = DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
        var terms = Terms with { Rates = [new(DateOnly.MinValue, 640)], Type = RepaymentType.InterestOnly };
        var end = D(start.Month >= 7 ? start.Year + 1 : start.Year, 6, 30);
        var plan = Of(start, end, Account(Cash, AccountType.Cash, 1_000_000_00), Account(Loan, AccountType.Loan, -owed, terms), Account(Id(9), AccountType.Property, 80000000)) with
        {
            Rentals = [new(Id(60), Id(9), Loan, 0)],
        };

        var result = Run(plan);

        Assert.Equal(226122, FirstCharge(result));   // a whole 31 days, December's or July's
        var year = Assert.Single(result.TaxYears);
        Assert.True(year.PartEstimated);
        Assert.Equal(-before + result.Amounts(EventKind.InterestCharged).Sum(), Assert.Single(year.Lines, l => l.Kind == TaxLineKind.NetRent).Cents);
        Assert.Equal(charges, result.Amounts(EventKind.InterestCharged).Count());
    }

    private static readonly LoanTerms ChargedThenRepaid = Terms with
    {
        Rates = [new(DateOnly.MinValue, 640)], Type = RepaymentType.InterestOnly, TermEnds = D(2053, 1, 1), Repayments = Monthly(D(2026, 1, 15)),
    };

    private static (long Cents, DateOnly On)[] Repayments(ForecastResult result) =>
        [.. result.Events.Where(e => e.Kind == EventKind.Repayment).Select(e => (e.AmountCents, e.Date))];

    [Theory]
    [InlineData(1, 0, 41826122, 226122, 226677)]     // the charge day: the balance is taken to have the charge in it
    [InlineData(10, 0, 41826122, 226122, 226677)]
    [InlineData(15, 0, 41826122, 226122, 226677)]    // the repayment's own day: the run makes it
    [InlineData(10, 4000000, 41804379, 204379, 204881)]
    public void EE_interest_charged_before_the_start_is_in_the_first_repayment(int startDay, long offset, long owed, long first, long second)
    {
        var plan = LoanFrom(D(2027, 1, startDay), D(2027, 2, 15), ChargedThenRepaid with { Offsets = [Other] }, Account(Other, AccountType.Offset, offset));
        plan = plan with { Accounts = [plan.Accounts[0], plan.Accounts[1] with { OpeningCents = -owed }, plan.Accounts[2]] };

        var result = Run(plan);

        Assert.Equal([(first, D(2027, 1, 15)), (second, D(2027, 2, 15))], Repayments(result));
        Assert.Equal([-second], result.Amounts(EventKind.InterestCharged));   // the charge before the start isn't made again
        Assert.Equal((-41600000, -41600000), (result.BalanceOn(Loan, D(2027, 1, 15)), result.BalanceOn(Loan, D(2027, 2, 15))));
    }

    [Fact]
    public void EE_interest_already_repaid_before_the_start_is_not_repaid_again()
    {
        ForecastResult From(LoanTerms terms) => Run(Of(D(2027, 1, 20), D(2027, 2, 15), Account(Cash, AccountType.Cash, 100000000), Account(Loan, AccountType.Loan, -41600000, terms)));

        Assert.Equal([(226122, D(2027, 2, 15))], Repayments(From(ChargedThenRepaid)));
        // The same when the terms give the next repayment as the first: the ones before it are taken to have been made on the same dates.
        Assert.Equal([(226122, D(2027, 2, 15))], Repayments(From(ChargedThenRepaid with { Repayments = Monthly(D(2027, 2, 15)) })));
    }

    [Fact]
    public void EE_the_next_repayment_as_the_first_still_covers_an_earlier_charge()
    {
        var plan = Of(D(2027, 1, 10), D(2027, 1, 31), Account(Cash, AccountType.Cash, 100000000),
            Account(Loan, AccountType.Loan, -41826122, ChargedThenRepaid with { Repayments = Monthly(D(2027, 1, 15)) }));

        Assert.Equal([(226122, D(2027, 1, 15))], Repayments(Run(plan)));
    }

    [Fact]
    public void EE_the_tax_year_counts_it_on_what_was_owed_before_it()
    {
        var plan = Of(D(2027, 1, 10), D(2027, 6, 30), Account(Cash, AccountType.Cash, 100000000), Account(Loan, AccountType.Loan, -41826122, ChargedThenRepaid),
            Account(Id(9), AccountType.Property, 80000000)) with { Rentals = [new(Id(60), Id(9), Loan, 0)] };

        var result = Run(plan);

        Assert.Equal(-1560969 + result.Amounts(EventKind.InterestCharged).Sum(), Assert.Single(Assert.Single(result.TaxYears).Lines, l => l.Kind == TaxLineKind.NetRent).Cents);
    }

    // 5. Tax with no pay to settle through.

    private static readonly SavingsTerms Saved = new([new(DateOnly.MinValue, 475)]);

    private static Event Settled(params PlanAccount[] accounts) =>
        Assert.Single(Run(Of(D(2026, 7, 1), D(2027, 10, 31), accounts)).Events, e => e.Kind == EventKind.TaxBill);

    [Fact]
    public void DD_tax_goes_through_the_account_that_received_the_income()
    {
        var bill = Settled(Account(Other, AccountType.Savings, 100000000, Saved));
        Assert.Equal((Other, -578352L, D(2027, 10, 31)), (bill.AccountId, bill.AmountCents, bill.Date));

        // The interest came into it, so it goes before an everyday account that received nothing.
        Assert.Equal(Other, Settled(Account(Cash, AccountType.Cash, 0), Account(Other, AccountType.Savings, 100000000, Saved)).AccountId);
    }

    [Fact]
    public void DD_or_else_an_everyday_account_even_a_joint_one()
    {
        // Dividends that are reinvested reach no account that holds cash.
        var shares = Account(Other, AccountType.Shares, 100000000, new GrowthTerms(0, 500));
        var bill = Settled(Account(Id(8), AccountType.Cash, 0, owners: BenOnly), Account(Cash, AccountType.Cash, 0, owners: Halves), shares);
        Assert.Equal(Cash, bill.AccountId);
    }

    [Fact]
    public void DD_and_with_no_account_it_warns()
    {
        var shares = Account(Other, AccountType.Shares, 100000000, new GrowthTerms(0, 475));
        var plan = Of(D(2026, 7, 1), D(2027, 10, 31), Account(Id(8), AccountType.Cash, 0, owners: BenOnly), shares);
        var result = Run(plan);

        var year = Assert.Single(result.TaxYears);
        Assert.True(year.SettledCents > 0);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal((WarningKind.TaxNotSettled, D(2027, 10, 31), year.SettledCents), (warning.Kind, warning.Date, warning.Cents));
        Assert.DoesNotContain(result.Events, e => e.Kind == EventKind.TaxBill);
        Assert.Empty(Run(plan with { End = D(2027, 10, 30) }).Warnings);
    }

    // The two new warnings.

    [Theory]
    [InlineData("2027-06-30", false)]
    [InlineData("2027-07-01", true)]
    [InlineData("2027-10-31", true)]
    [InlineData("2027-11-01", false)]
    public void Last_years_tax_is_said_to_be_missing_until_it_is_settled(string from, bool said)
    {
        var start = DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
        var pay = new Pay(Id(50), Ann, "Salary", Cash, 9200000, Monthly(D(2026, 1, 15)), null);
        var plan = Of(start, start.AddMonths(6), Account(Cash, AccountType.Cash, 0)) with { Pays = [pay] };

        var warnings = Run(plan).Warnings.Where(w => w.Kind == WarningKind.LastTaxYearLeftOut).ToList();

        Assert.Equal(said ? 1 : 0, warnings.Count);
        if (said) Assert.Contains("2026–27, settled by 31 October 2027, isn't included", warnings[0].Label);
        Assert.DoesNotContain(Run(plan with { Pays = [] }).Warnings, w => w.Kind == WarningKind.LastTaxYearLeftOut);
    }

    [Fact]
    public void Assumed_rates_say_that_tax_is_likely_overstated()
    {
        var pay = new Pay(Id(50), Ann, "Salary", Cash, 9200000, Monthly(D(2026, 1, 15)), null);
        var warning = Assert.Single(Run(Of(D(2028, 1, 1), D(2028, 8, 1), Account(Cash, AccountType.Cash, 0)) with { Pays = [pay] }).Warnings);

        Assert.Equal(WarningKind.AssumedTaxYear, warning.Kind);
        Assert.Contains("thresholds and the super cap are held still while pay rises, so tax is likely overstated", warning.Label);
    }

    /// <summary>
    /// A couple with a home, a rental, a card, savings, super and shares, for thirty years. The money in and out come from the
    /// reviewer's independent model of the whole forecast, with the rules of AA and CC added to it.
    /// </summary>
    [Fact]
    public void A_realistic_plan_ties_up_every_month()
    {
        Guid joint = Id(1), annCash = Id(2), benCash = Id(3), offset = Id(4), savings = Id(5), home = Id(6), rentalLoan = Id(7), card = Id(8), annSuper = Id(9),
            benSuper = Id(10), shares = Id(11), house = Id(12), unit = Id(13), car = Id(14), rental = Id(60);
        IReadOnlyList<Owner> sixty = [new(Ann, 6000, 1), new(Ben, 4000, 2)];
        var first = D(2026, 1, 1);
        Schedule Every(Frequency frequency, int month, int day, int year = 2026) => new(frequency, D(year, month, day));
        Flow Dated(int id, FlowKind kind, Guid account, long cents, Schedule schedule, Guid? to = null) => new(Id(id), $"{kind} {id}", kind, account, to, cents, schedule);

        var plan = new Plan(D(2026, 12, 25), D(2056, 12, 24), [new(Ann, "Ann", 1, 120000), new(Ben, "Ben", 2)],
            [
                Account(joint, AccountType.Cash, 850000, owners: Halves),
                Account(annCash, AccountType.Cash, 210000),
                Account(benCash, AccountType.Cash, 180000, owners: BenOnly),
                Account(offset, AccountType.Offset, 4500000, owners: Halves),
                Account(savings, AccountType.Savings, 2000000, new SavingsTerms([new(first, 50)], 425, BonusRule.WhenBalanceGrew), Halves),
                Account(home, AccountType.Loan, -61200000, new LoanTerms([new(first, 614)], RepaymentType.PrincipalAndInterest, null, D(2051, 3, 15),
                    Every(Frequency.Monthly, 1, 15), 420000, joint, [offset], 15), Halves),
                Account(rentalLoan, AccountType.Loan, -41600000, new LoanTerms([new(first, 640)], RepaymentType.InterestOnly, D(2029, 6, 30), D(2052, 12, 1),
                    Every(Frequency.Monthly, 1, 1), 0, joint, []), sixty),
                Account(card, AccountType.Card, -123690, new CardTerms(2099, 20, 4, true, 0, joint), Halves),
                Account(annSuper, AccountType.Super, 18200000, new GrowthTerms(600)),
                Account(benSuper, AccountType.Super, 14300000, new GrowthTerms(600), BenOnly),
                Account(shares, AccountType.Shares, 4200000, new GrowthTerms(600, 400, annCash)),
                Account(house, AccountType.Property, 94800000, new GrowthTerms(300), Halves),
                Account(unit, AccountType.Property, 62000000, new GrowthTerms(300), sixty),
                Account(car, AccountType.Vehicle, 3100000, new GrowthTerms(-1500), Halves),
            ],
            [
                new(Id(50), Ann, "Ann's pay", annCash, 11800000, Every(Frequency.Fortnightly, 7, 2), 315077, 50000, annSuper),
                new(Id(51), Ben, "Ben's pay", benCash, 9200000, Every(Frequency.Monthly, 7, 15), null, 0, benSuper),
            ],
            [
                Dated(101, FlowKind.Income, joint, 56000, Every(Frequency.Weekly, 7, 6)) with { Index = Indexation.Inflation, Tax = FlowTax.RentalIncome, RentalId = rental },
                Dated(102, FlowKind.Bill, joint, 4312, Every(Frequency.Weekly, 7, 6)) with { Index = Indexation.Inflation, Tax = FlowTax.RentalCost, RentalId = rental },
                Dated(103, FlowKind.Bill, joint, 65000, Every(Frequency.Quarterly, 8, 31)) with { Index = Indexation.Inflation, Tax = FlowTax.RentalCost, RentalId = rental },
                Dated(104, FlowKind.Bill, card, 140000, Every(Frequency.Yearly, 9, 12)) with { Index = Indexation.Own, OwnRateBp = 700, Tax = FlowTax.RentalCost, RentalId = rental },
                Dated(105, FlowKind.Income, benCash, 20000, Every(Frequency.Monthly, 7, 28)) with { Tax = FlowTax.Assessable },
                Dated(106, FlowKind.Transfer, annCash, 500000, Every(Frequency.Monthly, 7, 16), joint),
                Dated(107, FlowKind.Transfer, benCash, 520000, Every(Frequency.Monthly, 7, 16), joint),
                Dated(108, FlowKind.Transfer, joint, 50000, Every(Frequency.Monthly, 7, 20), savings),
                Dated(109, FlowKind.Transfer, joint, 30000, Every(Frequency.Fortnightly, 7, 3), offset),
                Dated(110, FlowKind.Bill, joint, 38000, Every(Frequency.Quarterly, 7, 31)) with { Index = Indexation.Inflation },
                Dated(111, FlowKind.Bill, card, 8900, Every(Frequency.Monthly, 7, 9)),
            ],
            [new(Id(201), "Groceries", joint, 37000), new(Id(202), "Fun", card, 15000)],
            [new(rental, unit, rentalLoan, 520000)],
            new(Sample.July, RateShifts: [new(D(2027, 8, 1), RateScope.Both, 25), new(D(2029, 2, 6), RateScope.VariableLoans, -50)]));

        var months = MonthSeries.From(Run(plan)).Skip(1).ToList();   // Run checks the identity for each of the 361

        (long In, long Out) Month(int year, int month) => months.Where(m => m.Date.Year == year && m.Date.Month == month).Select(m => (m.MoneyInCents, m.MoneyOutCents)).Single();
        Assert.Equal((391926L, 56312L), Month(2026, 12));
        Assert.Equal((1482638L, 940557L), Month(2027, 1));
        Assert.Equal((1659691L, 948949L), Month(2027, 10));
        Assert.Equal((3154866L, 410021L), Month(2056, 12));
        Assert.Equal((361, 904674561L, 392847273L), (months.Count, months.Sum(m => m.MoneyInCents), months.Sum(m => m.MoneyOutCents)));
    }
}
