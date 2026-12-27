using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

/// <summary>What a last look at the what-ifs found wrong. The figures are worked out by hand beside each.</summary>
public class WhatIfReviewTests
{
    private static readonly DateOnly Start = D(2026, 12, 28);
    private static readonly DateOnly End = D(2027, 12, 31);
    private static readonly Guid One = Id(901);
    private static readonly Guid Two = Id(902);
    private static readonly Guid Salary = Id(50);

    private static readonly LoanTerms Terms = new([new(DateOnly.MinValue, 600)], RepaymentType.PrincipalAndInterest, null, D(2057, 1, 1), Monthly(D(2027, 1, 1)), 0, Cash, []);

    private static readonly Plan Paid = Of(Start, End, Account(Cash, AccountType.Cash, 1_000_000_00)) with
    {
        Pays = [new(Salary, Ann, "Salary", Cash, 96_000_00, Monthly(D(2026, 7, 10)), 6_000_00)],
        Flows = [Flow(FlowKind.Income, 500_00, Monthly(D(2026, 7, 15))) with { Tax = FlowTax.Assessable }],
    };

    private static Plan Owing(long cents, LoanTerms? terms = null) =>
        Of(Start, End, Account(Cash, AccountType.Cash, 1_000_000_00), Account(Loan, AccountType.Loan, -cents, terms ?? Terms));

    private static ForecastResult Run(Plan plan, params Change[] changes)
    {
        var applied = ScenarioApplier.Apply(plan, changes);
        Assert.Empty(applied.LeftOut);
        var result = Forecaster.Run(applied.Plan);
        AssertAddsUp(result);
        return result;
    }

    // Nothing dated before today.

    public static TheoryData<string> Past => new("once", "ended", "once transfer", "job", "leave", "spending", "interest only");

    [Theory, MemberData(nameof(Past))]
    public void What_is_all_before_today_is_left_out_and_changes_nothing(string kind)
    {
        var plan = Paid with
        {
            Accounts = [.. Paid.Accounts, Account(Other, AccountType.Savings, 0), Account(Loan, AccountType.Loan, -300_000_00, Terms)],
            Spending = [new(Id(200), "Food", Cash, 200_00)],
        };
        Change change = kind switch
        {
            "once" => new AddFlow(One, Flow(FlowKind.Income, 20_000_00, Once(D(2026, 12, 15)), id: 901) with { Tax = FlowTax.Assessable }),
            "ended" => new AddFlow(One, Flow(FlowKind.Income, 1_000_00, new(Frequency.Weekly, D(2026, 8, 3), D(2026, 12, 24)), id: 901) with { Tax = FlowTax.Assessable }),
            "once transfer" => new AddFlow(One, Flow(FlowKind.Transfer, 1_000_00, Once(D(2026, 12, 15)), to: Other, id: 901)),
            "job" => new AddPay(One, new(One, Ann, "Second job", Cash, 52_000_00, new(Frequency.Weekly, D(2026, 7, 2), D(2026, 12, 24)), null)),
            "leave" => new ChangePay(One, Salary, D(2026, 9, 1), D(2026, 11, 30), null, 0),
            "spending" => new ChangeSpending(One, Id(200), D(2026, 9, 1), D(2026, 12, 27), null, 5_000),
            _ => new SetRepaymentType(One, Loan, D(2026, 9, 1), RepaymentType.InterestOnly, D(2026, 12, 27)),
        };

        var applied = ScenarioApplier.Apply(plan, [change]);

        Assert.Equal(new LeftOut(One, "Its date is before the forecast begins."), Assert.Single(applied.LeftOut));
        var (was, now) = (Forecaster.Run(plan), Forecaster.Run(applied.Plan));
        Assert.Equal(was.Events, now.Events);
        Assert.Equal(was.TaxYears.Select(y => y.SettledCents), now.TaxYears.Select(y => y.SettledCents));
    }

    [Fact]
    public void What_began_before_today_counts_for_tax_only_from_today()
    {
        var from = D(2026, 7, 2);
        Same(new AddPay(One, new(One, Ann, "Second job", Cash, 52_000_00, new(Frequency.Weekly, from), null)),
            new AddPay(One, new(One, Ann, "Second job", Cash, 52_000_00, new(Frequency.Weekly, from, Starting: Start), null)));
        Same(new AddFlow(One, Flow(FlowKind.Income, 100_00, new(Frequency.Weekly, from), id: 901) with { Tax = FlowTax.Assessable }),
            new AddFlow(One, Flow(FlowKind.Income, 100_00, new(Frequency.Weekly, from, Starting: Start), id: 901) with { Tax = FlowTax.Assessable }));
        Same(new ChangePay(One, Salary, from, null, null, 5_000), new ChangePay(One, Salary, Start, null, null, 5_000));
        Same(new ChangeFlow(One, Id(100), from, 900_00, null), new ChangeFlow(One, Id(100), Start, 900_00, null));
        Same(new EndFlow(One, Id(100), from), new EndFlow(One, Id(100), Start));

        static void Same(Change early, Change today)
        {
            var (one, other) = (Run(Paid, early), Run(Paid, today));
            Assert.Equal(other.TaxYears.Select(y => (y.EndsIn, y.Assessment.TaxableCents, y.SettledCents)), one.TaxYears.Select(y => (y.EndsIn, y.Assessment.TaxableCents, y.SettledCents)));
            Assert.Equal(other.BalanceOn(Cash, End), one.BalanceOn(Cash, End));
        }
    }

    [Fact]
    public void A_rate_set_from_before_today_changes_no_interest_from_before_it()
    {
        // $500,000.00 at 6% for the 27 days from the charge on 1 December, and at 3% for the 4 from today to 1 January:
        // 50,000,000 x (600 x 27 + 300 x 4) / 3,650,000 = 238,356.16 cents.
        var result = Run(Owing(500_000_00), new SetRate(One, Loan, D(2026, 10, 1), 300));

        Assert.Equal(-238_356, result.Amounts(EventKind.InterestCharged).First());
    }

    // Interest only.

    [Fact]
    public void Switching_to_interest_only_ends_the_repayment_that_was_set()
    {
        var set = Owing(500_000_00, Terms with { SetRepaymentCents = 4_000_00 });
        var result = Run(set, new SetRepaymentType(One, Loan, D(2027, 2, 1), RepaymentType.InterestOnly, null));

        Assert.Equal(4_000_00, Assert.Single(result.On(D(2027, 1, 1)), e => e.Kind == EventKind.Repayment).AmountCents);
        // A month's interest on what is owed, near enough $2,500.
        foreach (var month in Enumerable.Range(2, 11))
        {
            var day = D(2027, month, 1);
            Assert.Equal(-result.On(day).Single(e => e.Kind == EventKind.InterestCharged).AmountCents, result.On(day).Single(e => e.Kind == EventKind.Repayment).AmountCents);
        }

        // A repayment set for later comes back from its own date, wherever it is in the list.
        SetRepayment later = new(Two, Loan, D(2027, 6, 1), 3_000_00, null);
        SetRepaymentType only = new(One, Loan, D(2027, 2, 1), RepaymentType.InterestOnly, null);
        foreach (Change[] both in (Change[][])[[only, later], [later, only]])
        {
            result = Run(set, both);
            Assert.InRange(result.On(D(2027, 5, 1)).Single(e => e.Kind == EventKind.Repayment).AmountCents, 2_300_00, 2_600_00);
            Assert.Equal(3_000_00, result.On(D(2027, 6, 1)).Single(e => e.Kind == EventKind.Repayment).AmountCents);
        }
    }

    [Fact]
    public void Switching_to_interest_only_ends_a_repayment_that_another_change_set_before_it()
    {
        SetRepayment more = new(One, Loan, D(2027, 2, 1), 5_000_00, null);
        SetRepaymentType only = new(Two, Loan, D(2027, 6, 1), RepaymentType.InterestOnly, null);
        foreach (Change[] both in (Change[][])[[more, only], [only, more]])
        {
            var result = Run(Owing(500_000_00), both);
            Assert.Equal(5_000_00, result.On(D(2027, 5, 1)).Single(e => e.Kind == EventKind.Repayment).AmountCents);
            Assert.InRange(result.On(D(2027, 6, 1)).Single(e => e.Kind == EventKind.Repayment).AmountCents, 2_300_00, 2_600_00);
        }
    }

    // Paying a loan off.

    [Fact]
    public void A_lump_sum_pays_no_more_than_is_owed()
    {
        var result = Run(Owing(20_000_00), new OneOff(One, D(2027, 3, 10), Cash, Loan, 50_000_00, "Bonus"));

        Assert.Equal(0, result.BalanceOn(Loan, D(2027, 3, 10)));
        Assert.Equal(0, result.BalanceOn(Loan, End));
        // What was owed the day before, and the interest since 1 March on it: 9 days at 6%.
        var owed = -result.BalanceOn(Loan, D(2027, 3, 9));
        var paid = -result.On(D(2027, 3, 10), Cash).Single().AmountCents;
        Assert.Equal(owed + Rates.Interest(owed * 600 * 9), paid);
        Assert.DoesNotContain(result.Events, e => e.Date > D(2027, 3, 10));
        // Only the interest makes any difference.
        Assert.Equal(980_000_00 - result.Events.Where(e => e.Kind == EventKind.InterestCharged).Sum(e => -e.AmountCents), result.BalanceOn(Cash, End));
    }

    [Fact]
    public void Regular_extra_payments_stop_once_the_loan_is_cleared()
    {
        // $1,000.00 a month on top of the repayments clears $5,000.00 in May.
        var result = Run(Owing(5_000_00), new AddFlow(One, Flow(FlowKind.Transfer, 1_000_00, Monthly(D(2027, 1, 15)), to: Loan, id: 901)));

        Assert.Equal([1_000_00, 1_000_00, 1_000_00, 1_000_00], result.Amounts(EventKind.TransferIn, Loan).Take(4));
        Assert.Equal(5, result.Amounts(EventKind.TransferIn, Loan).Count());
        Assert.Equal(0, result.BalanceOn(Loan, D(2027, 5, 15)));
        Assert.Equal(0, result.BalanceOn(Loan, End));
        Assert.Equal(result.BalanceOn(Cash, D(2027, 5, 15)), result.BalanceOn(Cash, End));
    }

    [Fact]
    public void Money_moved_to_a_debt_without_terms_stops_at_what_is_owed_too()
    {
        var plan = Of(Start, End, Account(Cash, AccountType.Cash, 10_000_00), Account(Loan, AccountType.OtherDebt, -3_000_00));

        var result = Run(plan, new OneOff(One, D(2027, 3, 10), Cash, Loan, 5_000_00, "Pay it back"));

        Assert.Equal((7_000_00L, 0L), (result.BalanceOn(Cash, End), result.BalanceOn(Loan, End)));
    }

    [Fact]
    public void A_loan_without_terms_that_is_paid_off_early_takes_no_more()
    {
        // $3,000.00 at $100.00 a week takes 30 weeks. With $2,500.00 paid on 10 January, one week in, four are left.
        var plan = Of(Start, End, Account(Cash, AccountType.Cash, 10_000_00), Account(Loan, AccountType.Loan, -3_000_00)) with
        {
            Flows =
            [
                Flow(FlowKind.Bill, 100_00, new(Frequency.Weekly, D(2027, 1, 4), D(2027, 7, 26))) with { Debt = Loan },
                Flow(FlowKind.Income, 100_00, new(Frequency.Weekly, D(2027, 1, 4), D(2027, 7, 26)), Loan, id: 2) with { Debt = Loan },
            ],
        };

        var result = Run(plan, new OneOff(One, D(2027, 1, 10), Cash, Loan, 2_500_00, "Lump sum"));

        Assert.Equal((0L, D(2027, 2, 1)), (result.BalanceOn(Loan, End), result.Events[^1].Date));
        Assert.Equal(7_000_00, result.BalanceOn(Cash, End));
    }

    // An envelope that is set to an amount.

    /// <summary>$100.00 a week with a bill of $40.00 in it.</summary>
    private static Plan WithBill(DateOnly? last) => Of(Start, End, Account(Cash, AccountType.Cash, 1_000_000_00)) with
    {
        Flows = [Flow(FlowKind.Bill, 40_00, new(Frequency.Weekly, D(2026, 12, 30), last))],
        Spending = [new(Id(200), "Health", Cash, 60_00, Indexation.None, Kept: new(40_00, Bills: [new(Id(100), 40_00)]))],
    };

    private static long Week(ForecastResult result, DateOnly monday) =>
        -result.Events.Where(e => e.Kind == EventKind.Spending && e.Date >= monday && e.Date <= monday.AddDays(6)).Sum(e => e.AmountCents);

    [Fact]
    public void A_bill_that_ends_by_itself_frees_its_money_in_an_envelope_that_was_set_too()
    {
        ChangeSpending set = new(One, Id(200), D(2027, 2, 1), null, 80_00, null);

        var itself = Run(WithBill(D(2027, 6, 2)), set);
        Assert.Equal((40_00L, 40_00L), (Week(itself, D(2027, 5, 3)), Week(itself, D(2027, 8, 2))));
        // One that a change ends doesn't.
        var ended = Run(WithBill(null), set, new EndFlow(Two, Id(100), D(2027, 6, 7)));
        Assert.Equal((40_00L, 80_00L), (Week(ended, D(2027, 5, 3)), Week(ended, D(2027, 8, 2))));
        // Nor one that had ended before the amount was set.
        var before = Run(WithBill(D(2027, 1, 13)), set);
        Assert.Equal(80_00, Week(before, D(2027, 2, 1)));
    }

    [Fact]
    public void Half_of_an_amount_that_was_set_is_half_of_what_its_bills_leave()
    {
        var result = Run(WithBill(null), new ChangeSpending(One, Id(200), D(2027, 2, 1), null, 80_00, null), new ChangeSpending(Two, Id(200), D(2027, 5, 3), null, null, 5_000));

        Assert.Equal((40_00L, 20_00L), (Week(result, D(2027, 4, 5)), Week(result, D(2027, 5, 3))));
    }

    [Fact]
    public void A_set_amount_holds_whatever_repayment_a_change_makes()
    {
        var plan = Owing(500_000_00) with { Spending = [new(Id(200), "Housing", Cash, 1_000_00, Indexation.None, Repays: new([Loan]))] };
        ChangeSpending set = new(One, Id(200), D(2027, 2, 1), null, 1_000_00, null);
        SetRepaymentType only = new(Two, Loan, D(2027, 6, 1), RepaymentType.InterestOnly, null);
        foreach (Change[] both in (Change[][])[[set, only], [only, set]])
        {
            var result = Run(plan, both);
            // $2,997.76 a month is $691.80 a week, and a year's interest on what is owed then is about $573.
            Assert.InRange(Week(result, D(2027, 5, 3)), 308_00, 309_00);
            Assert.InRange(Week(result, D(2027, 6, 7)), 425_00, 430_00);
        }
    }
}
