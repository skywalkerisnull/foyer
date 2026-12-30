using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// Letters are the sections of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, where the expected values come from. Those
// without a letter were worked out the same way, with that script's functions.
public class LoanTests
{
    private static readonly DateOnly Start = D(2027, 1, 1);
    private static readonly DateOnly YearOn = D(2028, 1, 1);
    private static readonly PlanAccount Paying = Account(Cash, AccountType.Cash, 100_000_000_00);

    private static readonly LoanTerms Terms = new([new(DateOnly.MinValue, 600)], RepaymentType.PrincipalAndInterest, null, D(2057, 1, 1),
        Monthly(D(2027, 2, 1)), 0, Cash, []);

    private static readonly LoanTerms InterestOnly = Terms with
    {
        Rates = [new(Start, 640)], Type = RepaymentType.InterestOnly, InterestOnlyUntil = YearOn, TermEnds = D(2053, 1, 1),
    };

    private static ForecastResult Run(LoanTerms terms, DateOnly? end = null, long owed = 50000000, DateOnly? start = null,
        IReadOnlyList<Flow>? flows = null, IReadOnlyList<RateShift>? shifts = null, params PlanAccount[] more)
    {
        var plan = Of(start ?? Start, end ?? YearOn, [Paying, Account(Loan, AccountType.Loan, -owed, terms), .. more]);
        var result = Forecaster.Run(plan with { Flows = flows ?? [], Assumptions = new(July, RateShifts: shifts) });
        AssertAddsUp(result);
        return result;
    }

    private static long Owed(ForecastResult result, DateOnly date) => -result.BalanceOn(Loan, date);

    private static long InterestCharged(ForecastResult result) => -result.Amounts(EventKind.InterestCharged).Sum();

    private static long Repaid(ForecastResult result, DateOnly date) => Assert.Single(result.On(date), e => e.Kind == EventKind.Repayment).AmountCents;

    private static void IsJ(ForecastResult result)
    {
        Assert.Equal([-254795, -229930], result.Amounts(EventKind.InterestCharged).Take(2));
        Assert.Equal(-251907, result.Amounts(EventKind.InterestCharged).Last());
        Assert.All(result.Amounts(EventKind.Repayment), cents => Assert.Equal(299776, cents));
        Assert.Equal((49955019, 49885173, 49385498), (Owed(result, D(2027, 2, 1)), Owed(result, D(2027, 3, 1)), Owed(result, YearOn)));
        Assert.Equal(2982810, InterestCharged(result));
    }

    private static void IsL(ForecastResult result)
    {
        Assert.Equal(49685055, Owed(result, D(2027, 7, 1)));
        Assert.Equal(299776, Repaid(result, D(2027, 7, 1)));
        Assert.Equal((315780, 315780), (Repaid(result, D(2027, 8, 1)), Repaid(result, D(2027, 12, 1))));
    }

    /// <summary>What another account pays in each week is besides the loan's own repayment, never raises it, and stops with the loan.</summary>
    [Fact]
    public void A_weekly_transfer_from_another_account_is_paid_besides_the_repayment()
    {
        var other = Account(Other, AccountType.Cash, 100_000_000_00);
        var extra = Flow(FlowKind.Transfer, 1_000_00, new(Frequency.Weekly, D(2027, 1, 8)), Other, Loan);
        var (alone, both) = (Run(Terms, D(2042, 1, 1)), Run(Terms, D(2042, 1, 1), flows: [extra], more: other));

        var repayments = both.Amounts(EventKind.Repayment).ToList();
        Assert.All(repayments.SkipLast(1), cents => Assert.Equal(299776, cents));
        Assert.All(both.Amounts(EventKind.TransferIn, Loan).SkipLast(1), cents => Assert.Equal(1_000_00, cents));
        Assert.True(Owed(alone, D(2042, 1, 1)) > 0);
        Assert.Equal(0, Owed(both, D(2042, 1, 1)));
        var cleared = Assert.Single(both.Warnings, w => w.Kind == WarningKind.LoanPaidOff).Date;
        Assert.DoesNotContain(both.Events, e => e.Date > cleared && (e.AccountId == Loan || e.AccountId == Other || e.AccountId == Cash));
        // Everything that left the two accounts is what was borrowed and its interest.
        Assert.Equal(50000000 + InterestCharged(both), -both.Amounts(EventKind.TransferOut).Sum());
    }

    [Fact]
    public void J_principal_and_interest()
    {
        var result = Run(Terms);

        IsJ(result);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Interest_then_the_repayment_out_and_in()
    {
        var events = Run(Terms).On(D(2027, 2, 1)).ToList();

        Assert.Equal([(EventKind.InterestCharged, Loan, -254795L), (EventKind.TransferOut, Cash, -299776L), (EventKind.Repayment, Loan, 299776L)],
            events.Select(e => (e.Kind, e.AccountId, e.AmountCents)));
        Assert.All(events, e => Assert.Equal((SourceKind.Account, Loan, (Guid?)null), (e.Source, e.SourceId, e.ChangeId)));
    }

    [Fact]
    public void K_money_in_offset_saves_interest()
    {
        var result = Run(Terms with { Offsets = [Other] }, more: Account(Other, AccountType.Offset, 4000000));

        Assert.Equal((2736099, 49138787), (InterestCharged(result), Owed(result, YearOn)));
    }

    [Fact]
    public void K_an_offset_larger_than_the_loan_leaves_no_interest() =>
        Assert.Equal(0, InterestCharged(Run(Terms with { Offsets = [Other] }, more: Account(Other, AccountType.Offset, 60000000))));

    [Fact]
    public void An_overdrawn_or_missing_offset_counts_for_nothing()
    {
        IsJ(Run(Terms with { Offsets = [Other] }, more: Account(Other, AccountType.Offset, -4000000)));
        IsJ(Run(Terms with { Offsets = [Id(77)] }));
    }

    [Fact]
    public void L_a_rate_rise_works_the_repayment_out_again() => IsL(Run(Terms with { Rates = [new(Start, 600), new(D(2027, 7, 1), 650)] }));

    [Fact]
    public void L_by_a_general_shift()
    {
        IsL(Run(Terms, shifts: [new(D(2027, 7, 1), RateScope.VariableLoans, 50)]));
        IsL(Run(Terms, shifts: [new(D(2027, 7, 1), RateScope.Both, 25), new(D(2027, 7, 1), RateScope.VariableLoans, 25)]));
        IsJ(Run(Terms, shifts: [new(D(2027, 7, 1), RateScope.Savings, 50)]));
    }

    [Fact]
    public void J_a_fixed_loan_ignores_a_shift() =>
        IsJ(Run(Terms with { FixedUntil = D(2029, 1, 1) }, shifts: [new(D(2027, 7, 1), RateScope.VariableLoans, 50)]));

    [Fact]
    public void A_shift_reaches_a_loan_when_it_is_no_longer_fixed()
    {
        var result = Run(Terms with { FixedUntil = D(2027, 10, 1) }, shifts: [new(D(2027, 7, 1), RateScope.VariableLoans, 50)]);

        Assert.Equal((299776, 49536431), (Repaid(result, D(2027, 10, 1)), Owed(result, D(2027, 10, 1))));
        Assert.Equal((315730, 49442860), (Repaid(result, D(2027, 11, 1)), Owed(result, D(2027, 12, 1))));
    }

    [Fact]
    public void M_interest_only_then_principal_and_interest()
    {
        var result = Run(InterestOnly, D(2028, 3, 1), 41600000);

        var first = result.Events.Where(e => e.Date <= YearOn).ToList();
        Assert.Equal([226122, 204239], first.Where(e => e.Kind == EventKind.Repayment).Take(2).Select(e => e.AmountCents));
        Assert.Equal(-2662401, first.Where(e => e.Kind == EventKind.InterestCharged).Sum(e => e.AmountCents));
        Assert.Equal(41600000, Owed(result, YearOn));
        Assert.Equal((278293, 278293), (Repaid(result, D(2028, 2, 1)), Repaid(result, D(2028, 3, 1))));

        var warning = Assert.Single(result.Warnings);
        Assert.Equal((WarningKind.InterestOnlyEnded, YearOn, (Guid?)Loan, 278293L), (warning.Kind, warning.Date, warning.AccountId, warning.Cents));
        Assert.Contains("$2,782.93", warning.Label);
    }

    [Fact]
    public void N_the_final_repayment_is_what_is_left()
    {
        var result = Run(Terms with { SetRepaymentCents = 40000 }, owed: 100000);

        Assert.Equal([40000, 40000, 20895], result.Amounts(EventKind.Repayment));
        Assert.Equal(0, Owed(result, YearOn));
    }

    [Fact]
    public void O_a_set_repayment()
    {
        var result = Run(Terms with { SetRepaymentCents = 350000 });

        Assert.Equal((48765877, 2965877), (Owed(result, YearOn), InterestCharged(result)));
    }

    [Fact]
    public void P_money_paid_in()
    {
        var result = Run(Terms, flows: [Flow(FlowKind.Transfer, 2000000, Once(D(2027, 7, 1)), to: Loan)]);

        Assert.Equal((47324237, 2921549), (Owed(result, YearOn), InterestCharged(result)));
    }

    [Fact]
    public void The_last_repayment_of_the_term_clears_what_daily_interest_left()
    {
        var result = Run(Terms, D(2057, 6, 1));

        Assert.Equal(360, result.Amounts(EventKind.Repayment).Count());
        Assert.Equal((299776, 402821), (Repaid(result, D(2056, 12, 1)), Repaid(result, D(2057, 1, 1))));
        Assert.Equal(0, result.BalanceOn(Loan, D(2057, 6, 1)));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void A_final_repayment_between_charges_takes_the_interest_so_far()
    {
        var result = Run(Terms with { Repayments = new(Frequency.Fortnightly, D(2027, 1, 8)), SetRepaymentCents = 40000 }, owed: 100000);

        Assert.Equal([-286, -13], result.Amounts(EventKind.InterestCharged));
        Assert.Equal([40000, 40000, 20299], result.Amounts(EventKind.Repayment));
    }

    [Fact]
    public void A_loan_that_still_owes_at_the_end_of_its_term()
    {
        var result = Run(InterestOnly with { InterestOnlyUntil = null, TermEnds = D(2027, 6, 15) }, owed: 41600000);

        var warning = Assert.Single(result.Warnings);
        Assert.Equal((WarningKind.LoanNotCleared, D(2027, 6, 15), 41600000L), (warning.Kind, warning.Date, warning.Cents));
    }

    [Fact]
    public void A_loan_whose_term_is_already_over_warns_and_pays_its_interest()
    {
        foreach (var ends in new[] { D(2026, 1, 1), Start })
        {
            var result = Run(Terms with { TermEnds = ends }, D(2027, 2, 1));

            Assert.Equal((WarningKind.LoanNotCleared, Start), (Assert.Single(result.Warnings).Kind, result.Warnings[0].Date));
            Assert.Equal(254795, Repaid(result, D(2027, 2, 1)));
        }
    }

    [Fact]
    public void Set_repayments_are_never_less_than_the_minimum() => IsJ(Run(Terms with { SetRepaymentCents = 100 }));

    [Fact]
    public void Nothing_owed_does_nothing()
    {
        Assert.Empty(Run(Terms, owed: 0).Events);
        Assert.Empty(Run(Terms, owed: -500).Events);
        Assert.Empty(Run(InterestOnly, owed: 0).Warnings);
        Assert.Empty(Run(Terms with { TermEnds = Start }, owed: 0).Warnings);
        Assert.Empty(Run(Terms with { Rates = [], Repayments = new(Frequency.Once, Start) }, owed: 0).Events);
    }

    [Fact]
    public void No_rate_means_no_interest() =>
        Assert.Equal([138889], Run(Terms with { Rates = [] }).Amounts(EventKind.Repayment).Distinct());

    [Fact]
    public void Repaid_in_one_go() =>
        Assert.Equal([50000000 + 254795], Run(Terms with { Repayments = Once(D(2027, 2, 1)) }).Amounts(EventKind.Repayment));

    [Fact]
    public void A_charge_day_past_the_end_of_the_month()
    {
        var result = Run(Terms with { ChargeDay = 31, Repayments = Monthly(D(2028, 3, 1)) }, D(2028, 2, 29), 1000000, D(2028, 1, 31));

        var charge = Assert.Single(result.Events);
        Assert.Equal((D(2028, 2, 29), EventKind.InterestCharged, -4767L), (charge.Date, charge.Kind, charge.AmountCents));
    }

    /// <summary>A car bought on 1 February: the loan is there from the start, owing nothing until the money is drawn.</summary>
    [Fact]
    public void A_loan_drawn_later_has_its_repayment_worked_out_then()
    {
        var terms = Terms with { Rates = [new(Start, 850)], TermEnds = D(2032, 2, 1), Repayments = Monthly(D(2027, 3, 1)) };

        var result = Run(terms, D(2027, 4, 1), 0, flows: [Flow(FlowKind.Transfer, 3500000, Once(D(2027, 2, 1)), Loan, Cash)]);

        Assert.Equal([-22822, -24913], result.Amounts(EventKind.InterestCharged));
        Assert.Equal([71808, 71808], result.Amounts(EventKind.Repayment));
        Assert.Equal(3404119, Owed(result, D(2027, 4, 1)));
    }

    [Fact]
    public void Terms_can_change_on_a_date()
    {
        LoanChange ToSet(DateOnly from, long set) => new(from, Terms.Type, null, Terms.TermEnds, Terms.Repayments, set, Id(9));

        // O from the first day.
        var o = Run(Terms with { Changes = [ToSet(Start, 350000)] });
        Assert.Equal((48765877, 2965877), (Owed(o, YearOn), InterestCharged(o)));

        // From July, with nothing before it different, and everything of the loan's after it marked.
        var july = Run(Terms with { Changes = [ToSet(D(2027, 7, 1), 350000)] });
        Assert.Equal((49028577, 2977457), (Owed(july, YearOn), InterestCharged(july)));
        Assert.Equal(Run(Terms).Events.Where(e => e.Date < D(2027, 7, 1)), july.Events.Where(e => e.Date < D(2027, 7, 1)));
        Assert.All(july.Events.Where(e => e.Date >= D(2027, 7, 1)), e => Assert.Equal(Id(9), e.ChangeId));
    }

    [Fact]
    public void A_new_repayment_schedule_works_the_minimum_out_again()
    {
        var fortnightly = new LoanChange(D(2027, 6, 2), Terms.Type, null, Terms.TermEnds, new(Frequency.Fortnightly, D(2027, 7, 9)), 0);

        var result = Run(Terms with { Changes = [fortnightly] });

        Assert.Equal(49739540, Owed(result, D(2027, 6, 2)));
        Assert.Equal(138211, Repaid(result, D(2027, 7, 9)));
        Assert.Equal(138211, Repaid(result, D(2027, 7, 23)));
    }

    [Fact]
    public void A_rate_step_marks_what_it_changes()
    {
        var result = Run(Terms with { Rates = [new(Start, 600), new(D(2027, 7, 1), 650, Id(9))] });

        Assert.All(result.Events, e => Assert.Equal(e.Date < D(2027, 7, 1) ? null : (Guid?)Id(9), e.ChangeId));
    }

    [Fact]
    public void A_repayment_account_that_is_missing_is_refused() =>
        Assert.Contains("Loan 2", Assert.Throws<ArgumentException>(() => Run(Terms with { PaidFrom = Id(77) })).Message);

    // By hand: $600,000.00 at 6% is $98.63 a night, so 30 nights are $2,958.90 and 31 are $3,057.53.
    [Theory]
    [InlineData(15, 11, 16, new long[] { 295_890 }, 307_261)]            // the review's: 15 December isn't in the balance
    [InlineData(15, 10, 20, new long[] { 305_753, 297_398 }, 308_827)]   // two charges, and interest on the first in the second and third
    [InlineData(15, 12, 27, new long[] { }, 305_753)]                    // both are
    [InlineData(28, 12, 27, new long[] { 295_890 }, 307_261)]            // charged on the start, which no balance of the day before has
    public void What_was_charged_since_the_records_stop_is_charged_on_the_first_day(int chargeDay, int month, int day, long[] first, long next)
    {
        var start = D(2026, 12, 28);
        var terms = new LoanTerms([new(D(2026, 1, 1), 600)], RepaymentType.PrincipalAndInterest, null, D(2056, 12, 1), Monthly(D(2027, 3, 1)), 0, Cash, [], chargeDay);
        var loan = Account(Loan, AccountType.Loan, -60_000_000, terms) with { Known = new(D(2026, month, day), [], [], 5) };

        var result = Forecaster.Run(Of(start, D(2027, 1, 31), Account(Cash, AccountType.Cash, 1_000_000), loan));

        AssertAddsUp(result);
        Assert.Equal(first, result.On(start, Loan).Select(e => -e.AmountCents));
        Assert.Equal(-next, result.Events.Where(e => e.AccountId == Loan && e.Date > start).Select(e => e.AmountCents).First());
    }

    [Theory]
    [InlineData(12, 27, -60_295_890)]
    [InlineData(11, 16, -60_000_000)]
    public void Interest_is_in_the_first_tax_year_once_however_far_the_records_go(int month, int day, long opening)
    {
        // Twelve charges from 15 July to 15 June, for a year's nights: $36,000.00. One left out or counted twice is $2,958.90 away.
        var terms = new LoanTerms([new(D(2026, 1, 1), 600)], RepaymentType.InterestOnly, null, D(2056, 12, 1), Monthly(D(2026, 1, 20)), 0, Cash, [], 15);
        var plan = Of(D(2026, 12, 28), D(2026, 12, 31), Account(Cash, AccountType.Cash, 1_000_000), Account(Loan, AccountType.Loan, opening, terms) with { Known = new(D(2026, month, day), [], [], 5) },
            Account(Other, AccountType.Property, 80_000_000)) with { Rentals = [new(Other, Other, Loan, 0, true)] };

        var charged = Forecaster.Run(plan with { End = D(2027, 6, 30) }).TaxYears.Where(y => y.EndsIn == 2027).SelectMany(y => y.Lines).Where(l => l.Kind == TaxLineKind.NetRent).Sum(l => -l.Cents);

        Assert.InRange(charged, 3_600_000 - 25_000, 3_600_000 + 25_000);
    }
}
