using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// Letters are the sections of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, where the expected values come from. Those
// without a letter were worked out with that script's functions.
public class PayAndTaxYearTests
{
    private static readonly Guid Super = Id(4);
    private static readonly Guid Home = Id(5);
    private static readonly Guid Salary = Id(50);
    private static readonly Guid House = Id(60);

    private static readonly PlanAccount Everyday = Account(Cash, AccountType.Cash, 1_000_000_00);
    private static readonly PlanAccount Fund = Account(Super, AccountType.Super, 0);

    private static Pay Fortnightly(long gross, DateOnly first, long? net = null, long sacrifice = 0) =>
        new(Salary, Ann, "Salary", Cash, gross, new(Frequency.Fortnightly, first), net, sacrifice, Super);

    private static ForecastResult Run(DateOnly start, DateOnly end, IReadOnlyList<Pay> pays, IReadOnlyList<PlanAccount>? accounts = null,
        IReadOnlyList<Flow>? flows = null, IReadOnlyList<Rental>? rentals = null, int wageGrowthBp = 0, IReadOnlyList<PlanPerson>? people = null)
    {
        var result = Forecaster.Run(new(start, end, people ?? People, accounts ?? [Everyday, Fund], pays, flows ?? [], [], rentals ?? [],
            new(July, InflationBp: 0, WageGrowthBp: wageGrowthBp)));
        AssertAddsUp(result);
        return result;
    }

    private static TaxYearResult Year(ForecastResult result, int endsIn, Guid? person = null) =>
        Assert.Single(result.TaxYears, y => y.EndsIn == endsIn && y.PersonId == (person ?? Ann));

    private static long Line(TaxYearResult year, TaxLineKind kind) => Assert.Single(year.Lines, l => l.Kind == kind).Cents;

    private static IEnumerable<(TaxLineKind, long)> Lines(TaxYearResult year) => year.Lines.Select(l => (l.Kind, l.Cents));

    [Fact]
    public void Gross_per_pay() => Assert.Equal(453846, PayMaths.GrossPerPay(11800000, 26));

    [Theory]
    [InlineData(11800000, 26, 0, "2026-07-01", 345077)]
    [InlineData(9200000, 12, 0, "2026-07-01", 600334)]
    [InlineData(13000000, 26, 0, "2026-07-01", 376462)]
    [InlineData(11800000, 26, 50000, "2026-07-01", 311077)]
    [InlineData(13000000, 26, 0, "2027-07-01", 377492)]
    [InlineData(0, 26, 50000, "2026-07-01", 0)]
    public void Estimated_pay_after_tax(long gross, int perYear, long sacrifice, string on, long expected) =>
        Assert.Equal(expected, PayMaths.EstimatedNet(gross, perYear, sacrifice, TaxTables.For(DateOnly.Parse(on, System.Globalization.CultureInfo.InvariantCulture))));

    [Fact]
    public void A_payday_pays_then_adds_to_super_less_its_tax()
    {
        var day = D(2027, 1, 7);
        var result = Run(day, day, [Fortnightly(11800000, day)]);

        Assert.Equal([(EventKind.PayIn, Cash, 345077L), (EventKind.SuperContribution, Super, 54462L), (EventKind.ContributionsTax, Super, -8169L)],
            result.Events.Select(e => (e.Kind, e.AccountId, e.AmountCents)));
        Assert.All(result.Events, e => Assert.Equal((SourceKind.Pay, Salary), (e.Source, e.SourceId)));
    }

    [Fact]
    public void Salary_sacrifice_comes_out_of_pay_and_goes_to_super()
    {
        var day = D(2027, 1, 7);
        var result = Run(day, day, [Fortnightly(11800000, day, sacrifice: 50000)]);

        Assert.Equal([(EventKind.PayIn, 311077L), (EventKind.SuperContribution, 54462L), (EventKind.SuperContribution, 50000L), (EventKind.ContributionsTax, -15669L)],
            result.Events.Select(e => (e.Kind, e.AmountCents)));
    }

    [Fact]
    public void W_the_guarantee_stops_at_the_maximum_contribution_base()
    {
        var result = Run(D(2026, 7, 1), D(2027, 7, 1), [Fortnightly(30000000, D(2026, 7, 2))]);

        var contributions = result.Amounts(EventKind.SuperContribution).ToList();
        Assert.Equal([.. Enumerable.Repeat(138462L, 23), 65345, 138462], contributions);   // the last is the new year's first
    }

    [Theory]
    [InlineData(50000, false)]
    [InlineData(80000, true)]
    public void The_concessional_cap(long sacrifice, bool passed)
    {
        var result = Run(D(2026, 7, 1), D(2027, 6, 30), [Fortnightly(11800000, D(2026, 7, 2), sacrifice: sacrifice)]);

        Assert.Equal(passed ? [(WarningKind.ConcessionalCapPassed, 3496012L)] : [], result.Warnings.Where(w => w.Kind != WarningKind.LastTaxYearLeftOut).Select(w => (w.Kind, w.Cents)));
    }

    [Fact]
    public void Percentage_of_pay_scales_it_and_its_tax_is_worked_out_again()
    {
        var day = D(2027, 1, 7);
        var pay = Fortnightly(11800000, day, 345077);

        var half = Run(day, day, [pay with { PercentOfPayBp = 5000 }]);
        Assert.Equal([191211], half.Amounts(EventKind.PayIn));   // $59,000 a year: $9,285 of tax, not half of the tax on $118,000
        Assert.Equal([27231], half.Amounts(EventKind.SuperContribution));

        Assert.Empty(Run(day, day, [pay with { PercentOfPayBp = 0, SacrificePerPayCents = 50000 }]).Events);
    }

    [Fact]
    public void Half_of_a_salary_is_taxed_as_a_salary_of_half()
    {
        var day = D(2027, 1, 7);
        var half = Run(day, day, [Fortnightly(12000000, day) with { PercentOfPayBp = 5000 }]);

        Assert.Equal([193769], half.Amounts(EventKind.PayIn));   // $60,000 a year, less $9,620
        Assert.Equal(half.Amounts(EventKind.PayIn), Run(day, day, [Fortnightly(6000000, day)]).Amounts(EventKind.PayIn));
    }

    /// <summary>A payslip that takes more than the estimate, for a study loan say, takes its share more at less pay too.</summary>
    [Theory]
    [InlineData(335077, 10_000, 335077)]
    [InlineData(335077, 5_000, 186211)]
    [InlineData(355077, 5_000, 196211)]
    [InlineData(100, 1_000, 10887)]
    [InlineData(335077, 0, null)]
    public void What_a_payslip_takes_beyond_the_estimate_is_scaled(long net, int percentBp, int? expected)
    {
        var day = D(2027, 1, 7);
        var result = Run(day, day, [Fortnightly(11800000, day, net) with { PercentOfPayBp = percentBp }]);

        Assert.Equal(expected is { } cents ? [cents] : [], result.Amounts(EventKind.PayIn));
    }

    [Fact]
    public void Pays_step_with_wages()
    {
        var pay = Fortnightly(11800000, D(2027, 6, 24), 345077);

        var stepped = Run(D(2027, 6, 1), D(2027, 7, 8), [pay], wageGrowthBp: 300);
        Assert.Equal([345077, 355429], stepped.Amounts(EventKind.PayIn));
        Assert.Equal([54462, 56095], stepped.Amounts(EventKind.SuperContribution));   // 12% of 453846 and of 467462

        // Stated as at 1 July: it doesn't step that day.
        Assert.Equal([345077, 345077], Run(D(2027, 6, 1), D(2027, 7, 8), [pay with { AmountAsAt = D(2027, 7, 1) }], wageGrowthBp: 300).Amounts(EventKind.PayIn));
    }

    [Fact]
    public void U_a_year_of_pay_settles_after_it_ends()
    {
        var result = Run(D(2027, 1, 1), D(2028, 12, 31), [Fortnightly(11800000, D(2027, 1, 7), 345077)]);

        var year = Year(result, 2028);
        Assert.Equal([(TaxLineKind.Pay, 11799996L), (TaxLineKind.StandardDeduction, -100000L)], Lines(year));
        Assert.Equal((2744199, 2827994, -83795), (year.Assessment.PayableCents, year.WithheldCents, year.SettledCents));
        Assert.Equal((D(2028, 10, 31), false, true), (year.SettledOn, year.PartEstimated, year.Assumed));

        var refund = Assert.Single(result.On(D(2028, 10, 31)), e => e.Kind == EventKind.TaxRefund);
        Assert.Equal((Cash, 83795L, SourceKind.TaxYear, Ann), (refund.AccountId, refund.AmountCents, refund.Source, refund.SourceId));
        Assert.DoesNotContain(result.TaxYears, y => y.EndsIn == 2029);   // it hasn't ended
    }

    [Fact]
    public void Tax_still_due_is_paid_last()
    {
        // Entered pay after tax equal to the whole of it: nothing withheld, so all the year's tax is due.
        var pay = new Pay(Salary, Ann, "Salary", Cash, 9200000, new(Frequency.Yearly, D(2026, 9, 1)), 9200000);
        var plan = new Plan(D(2026, 7, 1), D(2027, 9, 1), People, [Everyday], [pay], [Flow(FlowKind.Bill, 100, Once(D(2027, 9, 1)))], [], [],
            new(July, WageGrowthBp: 0, SettlementMonth: 9, SettlementDay: 1));

        var result = Forecaster.Run(plan);

        Assert.Equal([(EventKind.PayIn, 9200000L), (EventKind.BillOut, -100L), (EventKind.TaxBill, -1964000L)],
            result.On(D(2027, 9, 1)).Select(e => (e.Kind, e.AmountCents)));
        Assert.Equal((0, 1964000), (Year(result, 2027).WithheldCents, Year(result, 2027).SettledCents));
    }

    [Fact]
    public void V_a_rental_loss_reduces_each_owners_tax()
    {
        Pay Yearly(Guid person, int id, long gross) => new(Id(id), person, "Salary", Cash, gross, new(Frequency.Yearly, D(2027, 8, 16)), null);
        var weekly = new Schedule(Frequency.Weekly, D(2027, 1, 4));
        var loan = new LoanTerms([new(D(2027, 1, 1), 640)], RepaymentType.InterestOnly, null, D(2053, 1, 1), Monthly(D(2027, 2, 1)), 0, Cash, []);

        var result = Run(D(2027, 1, 1), D(2028, 6, 30), [Yearly(Ann, 51, 11800000), Yearly(Ben, 52, 9200000)],
            [Everyday, Account(Home, AccountType.Property, 80000000, owners: Halves), Account(Loan, AccountType.Loan, -41600000, loan, Halves)],
            [
                Flow(FlowKind.Income, 56000, weekly, id: 101) with { Tax = FlowTax.RentalIncome, RentalId = House },
                Flow(FlowKind.Bill, 4312, weekly, id: 102) with { Tax = FlowTax.RentalCost, RentalId = House },
                Flow(FlowKind.Bill, 460000, new(Frequency.HalfYearly, D(2027, 9, 1), D(2028, 3, 1)), id: 103) with { Tax = FlowTax.RentalCost, RentalId = House },
            ],
            [new(House, Home, Loan, 520000)]);

        Assert.Equal(-2669695, result.Events.Where(e => e.Kind == EventKind.InterestCharged && e.Date >= D(2027, 7, 1)).Sum(e => e.AmountCents));
        var (ann, ben) = (Year(result, 2028, Ann), Year(result, 2028, Ben));
        Assert.Equal([(TaxLineKind.Pay, 11800000L), (TaxLineKind.NetRent, -710960L), (TaxLineKind.StandardDeduction, -100000L)], Lines(ann));
        Assert.Equal([(TaxLineKind.Pay, 9200000L), (TaxLineKind.NetRent, -710959L), (TaxLineKind.StandardDeduction, -100000L)], Lines(ben));
        Assert.Equal((2516693, 1684693), (ann.Assessment.PayableCents, ben.Assessment.PayableCents));
        Assert.Equal(House, ann.Lines[1].SourceId);
        Assert.All(result.TaxYears, y => Assert.Equal(y.Assessment.TaxableCents, Math.Max(0, y.Lines.Sum(l => l.Cents))));
    }

    [Fact]
    public void A_loss_that_cannot_reduce_other_income_waits_for_rent()
    {
        // $10,000 lost in each of two years, then $6,000 made in each of two.
        var pay = new Pay(Salary, Ann, "Salary", Cash, 9200000, new(Frequency.Yearly, D(2026, 8, 3)), null);
        Flow Cost(int year, int id) => Flow(FlowKind.Bill, 1000000, Once(D(year, 9, 1)), id: id) with { Tax = FlowTax.RentalCost, RentalId = House };
        Flow Rent(int year, int id) => Flow(FlowKind.Income, 600000, Once(D(year, 9, 1)), id: id) with { Tax = FlowTax.RentalIncome, RentalId = House };

        var result = Run(D(2026, 7, 1), D(2030, 6, 30), [pay], [Everyday, Account(Home, AccountType.Property, 80000000)],
            [Cost(2026, 101), Cost(2027, 102), Rent(2028, 103), Rent(2029, 104)], [new(House, Home, null, 0, LossesReduceOtherIncome: false)]);

        Assert.Equal([(TaxLineKind.Pay, 9200000L), (TaxLineKind.NetRent, -1000000L), (TaxLineKind.StandardDeduction, -100000L)], Lines(Year(result, 2027)));
        Assert.Equal([(TaxLineKind.Pay, 9200000L), (TaxLineKind.NetRent, -1000000L), (TaxLineKind.RentalLossCarried, 1000000L), (TaxLineKind.StandardDeduction, -100000L)], Lines(Year(result, 2028)));
        Assert.Equal([(TaxLineKind.Pay, 9200000L), (TaxLineKind.NetRent, 600000L), (TaxLineKind.RentalLossCarried, -600000L), (TaxLineKind.StandardDeduction, -100000L)], Lines(Year(result, 2029)));
        Assert.Equal([(TaxLineKind.Pay, 9200000L), (TaxLineKind.NetRent, 600000L), (TaxLineKind.RentalLossCarried, -400000L), (TaxLineKind.StandardDeduction, -100000L)], Lines(Year(result, 2030)));
        Assert.Equal([8100000, 9100000, 9100000, 9300000], result.TaxYears.Select(y => y.Assessment.TaxableCents));
    }

    [Fact]
    public void The_first_year_is_part_estimated_from_the_schedules()
    {
        var loan = new LoanTerms([new(D(2026, 1, 1), 640)], RepaymentType.InterestOnly, null, D(2053, 1, 1), Monthly(D(2026, 1, 1)), 0, Cash, []);
        var start = D(2026, 12, 25);
        var rent = Flow(FlowKind.Income, 100000, Monthly(D(2026, 1, 10)), id: 101) with { Tax = FlowTax.RentalIncome, RentalId = House };

        var result = Run(start, D(2027, 6, 30), [Fortnightly(11800000, D(2026, 7, 9), 345077)],
            [Everyday, Fund, Account(Home, AccountType.Property, 80000000), Account(Loan, AccountType.Loan, -41600000, loan)], [rent],
            [new(House, Home, Loan, 0)]);

        var year = Year(result, 2027);
        Assert.True(year.PartEstimated);
        Assert.All(result.Events, e => Assert.True(e.Date >= start));
        Assert.Equal(13, result.Amounts(EventKind.PayIn).Count());
        Assert.Equal(26 * 453846, Line(year, TaxLineKind.Pay));   // the 13 since, and 13 before
        Assert.Equal(26 * (453846 - 345077), year.WithheldCents);

        // Twelve months' rent, the six charges from 1 July to 1 December (183 days), and what the engine charged since.
        Assert.Equal(12 * 100000 - 1334847 + result.Amounts(EventKind.InterestCharged).Sum(), Line(year, TaxLineKind.NetRent));
    }

    [Fact]
    public void A_run_from_1_July_has_nothing_to_estimate() =>
        Assert.False(Year(Run(D(2026, 7, 1), D(2027, 6, 30), [Fortnightly(11800000, D(2026, 7, 2))]), 2027).PartEstimated);

    [Fact]
    public void A_year_without_its_own_figures_is_assumed_and_says_so_once()
    {
        var result = Run(D(2027, 7, 1), D(2030, 6, 30), [Fortnightly(11800000, D(2027, 7, 1))]);

        Assert.All(result.TaxYears, y => Assert.True(y.Assumed));
        var warning = Assert.Single(result.Warnings, w => w.Kind != WarningKind.LastTaxYearLeftOut);
        Assert.Equal((WarningKind.AssumedTaxYear, D(2028, 7, 13)), (warning.Kind, warning.Date));
        Assert.Contains("2027–28", warning.Label);
    }

    [Fact]
    public void Interest_and_share_income_are_the_owners_by_share()
    {
        PlanAccount[] accounts =
        [
            Everyday,
            Account(Id(6), AccountType.Savings, 2000000, new SavingsTerms([new(D(2027, 1, 1), 475)]), Halves),
            Account(Id(7), AccountType.Shares, 4200000, new GrowthTerms(0, 400, Cash), Halves),
        ];

        var result = Run(D(2027, 4, 1), D(2027, 6, 30), [], accounts);
        var interest = result.Amounts(EventKind.InterestEarned).ToList();
        Assert.Equal(7808, interest[0]);
        Assert.Equal(interest.Sum(), result.TaxYears.Sum(y => Line(y, TaxLineKind.Interest)));

        result = Run(D(2026, 7, 1), D(2027, 6, 30), [], accounts);
        Assert.Equal([84000, 84000], result.Amounts(EventKind.DividendIn));
        Assert.Equal([84000, 84000], result.TaxYears.Select(y => Line(y, TaxLineKind.Dividends)));
        Assert.All(result.TaxYears, y => Assert.Equal(Id(7), y.Lines.Single(l => l.Kind == TaxLineKind.Dividends).SourceId));
    }

    [Fact]
    public void Other_income_and_deductions()
    {
        var result = Run(D(2026, 7, 1), D(2027, 6, 30), [Fortnightly(11800000, D(2026, 7, 2), sacrifice: 50000)],
            flows: [Flow(FlowKind.Income, 100000, Monthly(D(2026, 7, 5))) with { Tax = FlowTax.Assessable }],
            people: [new(Ann, "Ann", 1, OtherDeductionsYearlyCents: 75000), new(Ben, "Ben", 2, OtherDeductionsYearlyCents: 75000)]);

        // Ben has nothing to deduct from, so no year. Ann's own deductions count toward the standard $1,000; the rest of it is added.
        var year = Assert.Single(result.TaxYears);
        Assert.Equal([(TaxLineKind.Pay, 11799996L), (TaxLineKind.SalarySacrifice, -1300000L), (TaxLineKind.OtherIncome, 1200000L), (TaxLineKind.OtherDeduction, -75000L), (TaxLineKind.StandardDeduction, -25000L)],
            Lines(year));
    }

    [Fact]
    public void Capital_works_count_from_the_purchase()
    {
        var bought = new Rental(House, Home, null, 520000, From: D(2028, 1, 1));

        var result = Run(D(2026, 7, 1), D(2029, 6, 30), [], [Everyday, Account(Home, AccountType.Property, 0)], rentals: [bought]);

        Assert.Equal([(2028, -258579L), (2029, -520000L)], result.TaxYears.Select(y => (y.EndsIn, Line(y, TaxLineKind.NetRent))));   // 182 of 366 days
    }

    [Fact]
    public void Broken_pays_and_rentals_are_refused()
    {
        void Refused(string expected, Pay? pay = null, Rental? rental = null, Flow? flow = null) =>
            Assert.Contains(expected, Assert.Throws<ArgumentException>(() => Run(D(2027, 1, 1), D(2027, 1, 31),
                pay is null ? [] : [pay], flows: flow is null ? [] : [flow], rentals: rental is null ? [] : [rental])).Message);

        var pay = Fortnightly(11800000, D(2027, 1, 7));
        Refused("Salary", pay with { Account = Id(77) });
        Refused("Salary", pay with { SuperAccount = Id(77) });
        Refused("Salary", pay with { PersonId = Id(77) });
        Refused("Salary", pay with { GrossYearlyCents = -1 });
        Refused("A rental", rental: new(House, Id(77), null, 0));
        Refused("Income 100", flow: Flow(FlowKind.Income, 1, Once(D(2027, 1, 7))) with { Tax = FlowTax.RentalIncome, RentalId = House });
    }

    [Fact]
    public void Odd_pays_run()
    {
        var pay = Fortnightly(0, D(2027, 1, 7), sacrifice: 50000);
        Assert.Empty(Run(D(2027, 1, 1), D(2027, 1, 31), [pay]).Events);
        Assert.Single(Run(D(2027, 1, 1), D(2027, 1, 31), [pay with { GrossYearlyCents = 100, SacrificePerPayCents = 0, SuperAccount = null, Schedule = Once(D(2027, 1, 7)) }]).Events);
    }
}
