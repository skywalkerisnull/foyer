using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// The expected values are from "GG" of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py.
public class EnvelopeRepaymentTests
{
    private static readonly Guid Envelope = Id(200);
    private static readonly Guid Change = Id(300);
    private static readonly DateOnly Start = D(2027, 1, 1);

    private static readonly LoanTerms LoanJ = new([new(D(2026, 1, 1), 600)], RepaymentType.PrincipalAndInterest, null, D(2056, 12, 1), Monthly(Start), 0, Cash, []);

    private static Plan Covering(AccountTerms terms, long owed, AccountType type = AccountType.Loan, long weekly = 100_000, bool covers = true) =>
        Of(Start, D(2028, 3, 31), Account(Cash, AccountType.Cash, 100_000_000), Account(Loan, type, -owed, terms)) with
        {
            Spending = [new(Envelope, "Home", Cash, weekly, Indexation.None, Repays: covers ? new([Loan]) : null)],
        };

    /// <summary>What was spent from a Monday to the Sunday after it.</summary>
    private static long Week(ForecastResult result, DateOnly monday)
    {
        AssertAddsUp(result);
        Assert.Equal(DayOfWeek.Monday, monday.DayOfWeek);
        return -result.Events.Where(e => e.Kind == EventKind.Spending && e.Date >= monday && e.Date <= monday.AddDays(6)).Sum(e => e.AmountCents);
    }

    private static ForecastResult Run(Plan plan, params Change[] changes)
    {
        var applied = ScenarioApplier.Apply(plan, changes);
        Assert.Empty(applied.LeftOut);
        return Forecaster.Run(applied.Plan);
    }

    [Theory]
    [InlineData(100_000, true, 30_820)]
    [InlineData(100_000, false, 100_000)]
    [InlineData(69_180, true, 0)]
    [InlineData(50_000, true, 0)]      // less than the repayment: nothing is spent, and never less than nothing
    public void An_envelope_is_less_the_repayment_it_covers(long weekly, bool covers, long spent)
    {
        var result = Run(Covering(LoanJ, 50_000_000, weekly: weekly, covers: covers));

        Assert.Equal(spent, Week(result, D(2027, 1, 4)));
        Assert.Equal(spent, Week(result, D(2028, 3, 20)));
        Assert.Equal(-299_776, result.Amounts(EventKind.TransferOut).First());
    }

    [Fact]
    public void It_follows_the_repayment_when_interest_only_ends()
    {
        var terms = new LoanTerms([new(D(2026, 1, 1), 640)], RepaymentType.InterestOnly, D(2028, 1, 1), D(2053, 1, 1), Monthly(Start), 0, Cash, []);

        // $416,000.00 and the interest charged for December, as in "EE": 1 January repays that.
        var result = Run(Covering(terms, 41_826_126));

        Assert.Equal(48_800, Week(result, D(2027, 1, 4)));
        Assert.Equal(48_800, Week(result, D(2027, 12, 20)));
        // Saturday 1 January 2028 is the last interest only day, and Sunday the first under the new repayment.
        Assert.Equal(48_800 * 6 / 7 - 48_800 * 5 / 7, SpentOn(D(2028, 1, 1)));
        Assert.Equal(35_778 - 35_778 * 6 / 7, SpentOn(D(2028, 1, 2)));
        Assert.Equal(35_778, Week(result, D(2028, 1, 3)));

        long SpentOn(DateOnly day) => -result.On(day, Cash).Single(e => e.Kind == EventKind.Spending).AmountCents;
    }

    [Theory]
    [InlineData(400_000, 7_692)]
    [InlineData(500_000, 0)]
    public void A_scenario_that_raises_the_repayment_leaves_less_to_spend(long repayment, long spent)
    {
        var result = Run(Covering(LoanJ, 50_000_000), new SetRepayment(Change, Loan, D(2027, 6, 1), repayment, null));

        Assert.Equal(30_820, Week(result, D(2027, 5, 17)));
        Assert.Equal(spent, Week(result, D(2027, 6, 7)));
    }

    [Fact]
    public void A_scenario_sets_an_envelopes_whole_amount()
    {
        var from = D(2027, 6, 7);
        // The repayment is $691.80 of it.
        var enough = Run(Covering(LoanJ, 50_000_000), new ChangeSpending(Change, Envelope, from, null, 80_000, null));
        Assert.Equal(10_820, Week(enough, from));
        Assert.DoesNotContain(enough.Warnings, w => w.Kind == WarningKind.BillsPassAmount);
        // It comes to more than the amount, so it is paid and nothing is spent.
        var short_ = Run(Covering(LoanJ, 50_000_000), new ChangeSpending(Change, Envelope, from, null, 20_000, null));
        Assert.Equal(0, Week(short_, from));
        Assert.Equal((from, 69_180L, "Home"), short_.Warnings.Where(w => w.Kind == WarningKind.BillsPassAmount).Select(w => (w.Date, w.Cents, w.Label)).Single());
        // Half of the 30,820 that is left.
        Assert.Equal(15_410, Week(Run(Covering(LoanJ, 50_000_000), new ChangeSpending(Change, Envelope, from, null, null, 5_000)), from));
    }

    [Theory]
    [InlineData(12_000, 3_507, null)]
    [InlineData(5_000, 0, 8_493)]
    public void An_amount_that_is_set_has_the_bills_in_it(long set, long spent, int? needed)
    {
        // $368.00 a month is $84.93 a week, of $100.00.
        var plan = Of(Start, D(2027, 12, 31), Account(Cash, AccountType.Cash, 100_000_000)) with
        {
            Flows = [Flow(FlowKind.Bill, 36_800, Monthly(D(2027, 1, 20)))],
            Spending = [new(Envelope, "Health", Cash, 1_507, Indexation.None, Kept: new(8_493))],
        };

        var result = Run(plan, new ChangeSpending(Change, Envelope, D(2027, 3, 1), null, set, null));

        Assert.Equal((1_507L, spent), (Week(result, D(2027, 2, 1)), Week(result, D(2027, 3, 8))));
        Assert.Equal(needed, result.Warnings.Where(w => w.Kind == WarningKind.BillsPassAmount).Select(w => (int?)w.Cents).SingleOrDefault());
        Assert.Equal(12, result.Amounts(EventKind.BillOut).Count());
    }

    [Fact]
    public void What_a_cleared_loan_no_longer_takes_is_not_spent()
    {
        // Repaid on 1 January and 1 February, with nothing left after it.
        var result = Run(Covering(LoanJ with { SetRepaymentCents = 400_000 }, 600_000));

        Assert.Equal(7_692, Week(result, D(2027, 1, 4)));
        Assert.Equal(7_692, Week(result, D(2027, 2, 8)));
    }

    [Fact]
    public void A_card_it_covers_is_paid_from_it_too()
    {
        var set = Run(Covering(new CardTerms(0, 1, 15, false, 20_000, Cash), 60_000, AccountType.Card));
        Assert.Equal(95_384, Week(set, D(2027, 1, 4)));
        Assert.Equal(95_384, Week(set, D(2027, 3, 22)));
        Assert.Equal(4_616, Assert.Single(set.Warnings, w => w.Kind == WarningKind.EnvelopeFreed).Cents);

        // Paid on 15 January, and there is nothing to pay on 15 February.
        var full = Run(Covering(new CardTerms(0, 1, 15, true, 0, Cash), 300_000, AccountType.Card));
        Assert.Equal(30_769, Week(full, D(2027, 1, 18)));
        Assert.Equal(100_000, Week(full, D(2027, 2, 22)));
    }

    [Fact]
    public void Prices_raise_only_what_repayments_leave()
    {
        // $1,000.00 less $691.80 leaves $308.20, and 2.5% more is $315.91 (7.705 rounds up).
        var plan = Covering(LoanJ, 50_000_000) with { Spending = [new(Envelope, "Home", Cash, 100_000, Repays: new([Loan]))] };

        var result = Run(plan with { Assumptions = plan.Assumptions with { InflationBp = 250 } });

        Assert.Equal((30_820L, 31_591L), (Week(result, D(2027, 6, 21)), Week(result, D(2027, 7, 5))));
    }

    [Theory]
    [InlineData(false, 30_820, 69_180)]     // other spending goes on as it was
    [InlineData(true, 0, 100_000)]          // nothing else to spend it on
    public void A_cleared_loan_frees_its_money(bool only, long spent, long freed)
    {
        // $2,997.76 a month, and one repayment left after 1 January.
        var plan = Covering(LoanJ with { SetRepaymentCents = 299_776 }, 500_000) with { Spending = [new(Envelope, "Home", Cash, 100_000, Indexation.None, Repays: new([Loan], Only: only))] };

        var result = Run(plan);

        Assert.Equal((30_820L, spent), (Week(result, D(2027, 1, 4)), Week(result, D(2027, 3, 1))));
        var said = Assert.Single(result.Warnings, w => w.Kind == WarningKind.EnvelopeFreed);
        Assert.Equal((D(2027, 2, 2), Loan, freed, "Home"), (said.Date, said.AccountId!.Value, said.Cents, said.Label));
    }

    // From here "HH" and "II".

    private static readonly Guid Shares = Id(9);

    private static Plan Putting(params SpendingLine[] lines) =>
        Of(Start, D(2027, 12, 31), Account(Cash, AccountType.Cash, 100_000_000), Account(Loan, AccountType.Loan, -50_000_000, LoanJ), Account(Shares, AccountType.Shares, 0),
            Account(Other, AccountType.Cash, 0)) with { Spending = lines };

    [Fact]
    public void An_envelope_puts_its_money_into_accounts_and_only_what_is_spent_or_leaves_cash_is_money_out()
    {
        var plan = Putting(new(Envelope, "Home", Cash, 30_000, Indexation.None, ToAccount: Shares), new(Envelope, "Home", Cash, 10_000, Indexation.None, ToAccount: Other));

        var result = Run(plan);

        AssertAddsUp(result);
        Assert.Equal([132_857L, 44_285L], new[] { Shares, Other }.Select(a => result.Events.Where(e => e.AccountId == a && e.Date.Year == 2027 && e.Date.Month == 3).Sum(e => e.AmountCents)));
        // Savings is cash too, so what goes there hasn't left. The loan's repayment has.
        var march = MonthSeries.From(result).Single(m => m.Date == D(2027, 3, 31));
        Assert.Equal((0L, 132_857L + 299_776L), (march.MoneyInCents, march.MoneyOutCents));
    }

    [Fact]
    public void Repayments_come_off_the_parts_of_an_envelope_once()
    {
        SpendingLine Part(long weekly, Guid? to) => new(Envelope, "Home", Cash, weekly, Indexation.None, Repays: new([Loan], (int)(weekly / 10)), ToAccount: to);

        var result = Run(Putting(Part(30_000, Shares), Part(10_000, Other), Part(60_000, null)));

        long Into(EventKind kind, Guid account) => Math.Abs(result.Events.Where(e => e.Kind == kind && e.AccountId == account && e.Source == SourceKind.Spending && e.Date >= D(2027, 1, 4) && e.Date <= D(2027, 1, 10)).Sum(e => e.AmountCents));
        Assert.Equal((9_246L, 3_082L, 18_492L), (Into(EventKind.TransferIn, Shares), Into(EventKind.TransferIn, Other), Into(EventKind.Spending, Cash)));
    }

    [Fact]
    public void A_change_to_all_spending_leaves_what_goes_into_accounts()
    {
        var plan = Putting(new(Envelope, "Home", Cash, 30_000, ToAccount: Shares), new(Id(201), "Food", Cash, 20_000));

        var changed = ScenarioApplier.Apply(plan, [new ChangeSpending(Change, null, Start, null, null, 5_000)]).Plan.Spending;

        Assert.Equal([(30_000L, (Guid?)null), (10_000L, Change)], changed.Where(l => !(l.To < Start)).Select(l => (l.WeeklyCents, l.ChangeId)));
    }

    [Theory]
    [InlineData(null, 240_000)]
    [InlineData("2026-12-31", 1_311_123)]
    public void Interest_that_no_terms_charge_comes_off_the_rent(string? until, long net)
    {
        var plan = Of(D(2026, 7, 1), D(2027, 12, 31), Account(Cash, AccountType.Cash, 0), Account(Shares, AccountType.Property, 80_000_000)) with
        {
            Flows = [Flow(FlowKind.Income, 200_000, Monthly(D(2026, 7, 1))) with { Index = Indexation.None, Tax = FlowTax.RentalIncome, RentalId = Id(60) }],
            Rentals = [new(Id(60), Shares, null, 0, InterestYearlyCents: 2_160_000, InterestUntil: until is null ? null : DateOnly.Parse(until, System.Globalization.CultureInfo.InvariantCulture))],
        };

        Assert.Equal(net, Run(plan).TaxYears.First(y => y.EndsIn == 2027).Lines.Single(l => l.Kind == TaxLineKind.NetRent).Cents);
    }
}
