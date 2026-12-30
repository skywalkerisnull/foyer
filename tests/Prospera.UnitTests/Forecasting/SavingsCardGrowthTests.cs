using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// Expected values come from sections H, I, Q and "Growth" of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, or were
// worked out with that script's functions.
public class SavingsCardGrowthTests
{
    private static readonly PlanAccount Everyday = Account(Cash, AccountType.Cash, 1_000_000_00);

    private static ForecastResult Run(DateOnly start, DateOnly end, AccountType type, long opening, AccountTerms terms,
        IReadOnlyList<Flow>? flows = null, IReadOnlyList<RateShift>? shifts = null)
    {
        var plan = Of(start, end, Everyday, Account(Other, type, opening, terms));
        var result = Forecaster.Run(plan with { Flows = flows ?? [], Assumptions = new(July, RateShifts: shifts) });
        AssertAddsUp(result);
        return result;
    }

    [Fact]
    public void Q_a_bonus_when_the_balance_grew()
    {
        var result = Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Savings, 2000000,
            new SavingsTerms([new(D(2027, 1, 1), 50)], 425, BonusRule.WhenBalanceGrew),
            [Flow(FlowKind.Transfer, 50000, new(Frequency.Monthly, D(2027, 1, 15), D(2027, 2, 15)), to: Other)]);

        Assert.Equal([(D(2027, 1, 31), 8179L, 2058179L), (D(2027, 2, 28), 7591L, 2115770L), (D(2027, 3, 31), 898L, 2116668L)],
            result.Events.Where(e => e.Kind == EventKind.InterestEarned).Select(e => (e.Date, e.AmountCents, e.BalanceAfterCents)));
    }

    [Fact]
    public void H_a_month_without_a_bonus()
    {
        var result = Run(D(2027, 4, 1), D(2027, 4, 30), AccountType.Savings, 2000000, new SavingsTerms([new(D(2027, 1, 1), 475)], 425));

        var interest = Assert.Single(result.Events);
        Assert.Equal((D(2027, 4, 30), 7808L, SourceKind.Account, Other), (interest.Date, interest.AmountCents, interest.Source, interest.SourceId));
    }

    [Fact]
    public void A_bonus_always_and_a_shift_in_savings_rates()
    {
        // The 12 days from 20 to 31 January and the 19 waiting at the start, at 0.50 + 4.25 + 0.50.
        var terms = new SavingsTerms([new(D(2027, 1, 1), 50)], 425, BonusRule.Always);
        RateShift Shift(RateScope scope) => new(D(2027, 1, 20), scope, 50, Id(9));

        var shifted = Run(D(2027, 1, 20), D(2027, 1, 31), AccountType.Savings, 2000000, terms, shifts: [Shift(RateScope.Savings)]);
        var both = Run(D(2027, 1, 20), D(2027, 1, 31), AccountType.Savings, 2000000, terms, shifts: [Shift(RateScope.Both), Shift(RateScope.VariableLoans)]);

        Assert.Equal((8918L, (Guid?)Id(9)), (Assert.Single(shifted.Events).AmountCents, shifted.Events[0].ChangeId));
        Assert.Equal(shifted.Events, both.Events);
    }

    [Fact]
    public void An_account_is_paid_nothing_for_the_nights_it_is_an_offset()
    {
        long[] Paid(DateOnly start, params DaySpan[] unpaid) => [.. Run(start, D(2027, 3, 31), AccountType.Savings, 2000000, new SavingsTerms([new(D(2027, 1, 1), 475)], Unpaid: unpaid)).Events.Select(e => e.AmountCents)];

        // $20,000 at 4.75% is $2.6027 a night: 14 nights of January are $36.44, then 28 at $2.6075 and 31 at $2.6170 with what was paid before.
        Assert.Equal([3644, 7301, 8113], Paid(D(2027, 1, 1), new DaySpan(null, D(2027, 1, 17))));
        // From a start part way through, the nights before it are counted the same way.
        Assert.Equal(3644, Paid(D(2027, 1, 25), new DaySpan(null, D(2027, 1, 17)))[0]);
        // One that begins later stops it, and the nights before are still paid.
        Assert.Equal([3644], Paid(D(2027, 1, 1), new DaySpan(D(2027, 1, 15), null)));
    }

    [Fact]
    public void Offset_overdrawn_and_empty_accounts_earn_nothing()
    {
        var terms = new SavingsTerms([new(D(2027, 1, 1), 475)]);

        Assert.Empty(Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Offset, 2000000, terms).Events);
        Assert.Empty(Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Savings, -2000000, terms).Events);
        Assert.Empty(Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Savings, 0, terms).Events);
        Assert.Empty(Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Savings, 2000000, new SavingsTerms([])).Events);
    }

    [Fact]
    public void A_card_paid_in_full_pays_its_statement_without_interest()
    {
        var purchases = new[]
        {
            Flow(FlowKind.Bill, 23690, Once(D(2027, 1, 20)), Other, id: 101),   // on the statement day: on that statement
            Flow(FlowKind.Bill, 5000, Once(D(2027, 1, 21)), Other, id: 102),    // the day after: on the next
        };

        var result = Run(D(2027, 1, 15), D(2027, 3, 31), AccountType.Card, -100000, new CardTerms(2099, 20, 14, true, 0, Cash), purchases);

        Assert.Equal([(D(2027, 2, 14), 123690L), (D(2027, 3, 14), 5000L)],
            result.Events.Where(e => e.Kind == EventKind.CardPayment).Select(e => (e.Date, e.AmountCents)));
        Assert.Equal([-123690, -5000], result.Amounts(EventKind.TransferOut, Cash));
        Assert.Empty(result.Amounts(EventKind.InterestCharged));
        Assert.Equal(0, result.BalanceOn(Other, D(2027, 3, 31)));
    }

    /// <summary>The statement before the start isn't known. What is owed at the start stands in for it.</summary>
    [Fact]
    public void A_card_due_before_the_first_statement_pays_what_was_owed_at_the_start()
    {
        var result = Run(D(2027, 1, 1), D(2027, 1, 31), AccountType.Card, -123690, new CardTerms(2099, 20, 14, true, 0, Cash),
            [Flow(FlowKind.Bill, 5000, Once(D(2027, 1, 5)), Other)]);

        Assert.Equal([123690], result.Amounts(EventKind.CardPayment));
    }

    [Fact]
    public void I_a_card_that_carries_a_balance_is_charged_on_the_statement_day()
    {
        // 20 November to 19 December is 30 days. The first payment is on 14 January.
        var terms = new CardTerms(2099, 20, 14, false, 10000, Cash);
        var result = Run(D(2027, 11, 20), D(2027, 12, 20), AccountType.Card, -300000, terms with { SetPaymentCents = 0 });
        Assert.Equal([-5176], result.Amounts(EventKind.InterestCharged));

        // Then, from the start of a statement period: 31 days on 305176, less 10000 from 14 January.
        result = Run(D(2027, 12, 20), D(2028, 1, 20), AccountType.Card, -305176, terms);
        Assert.Equal([10000], result.Amounts(EventKind.CardPayment));
        Assert.Equal((D(2028, 1, 20), -5406L, -300582L), Assert.Single(result.Events.Where(e => e.Kind == EventKind.InterestCharged)
            .Select(e => (e.Date, e.AmountCents, e.BalanceAfterCents))));
    }

    [Fact]
    public void A_card_never_pays_more_than_it_owes()
    {
        var result = Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Card, -15000, new CardTerms(0, 20, 14, false, 10000, Cash));

        Assert.Equal([10000, 5000], result.Amounts(EventKind.CardPayment));
        Assert.Empty(Run(D(2027, 1, 1), D(2027, 3, 31), AccountType.Card, 500, new CardTerms(2099, 31, 31, true, 0, Cash)).Events);
    }

    [Theory]
    [InlineData(AccountType.Property, 94800000, 300, 97683433)]
    [InlineData(AccountType.Vehicle, 3100000, -1500, 2665673)]
    public void Growth_at_each_month_end(AccountType type, long opening, int rateBp, long expected)
    {
        var result = Run(D(2027, 1, 1), D(2027, 12, 31), type, opening, new GrowthTerms(rateBp));

        Assert.Equal(expected, result.BalanceOn(Other, D(2027, 12, 31)));
        Assert.Equal(12, result.Amounts(EventKind.Growth).Count());
        Assert.Equal(opening, result.BalanceOn(Other, D(2027, 1, 30)));
    }

    [Fact]
    public void Shares_pay_income_twice_a_year()
    {
        var result = Run(D(2027, 1, 1), D(2027, 12, 31), AccountType.Shares, 4200000, new GrowthTerms(0, 400, Cash));

        // The source is the shares, whose owners it is income of.
        Assert.Equal([(D(2027, 3, 31), Cash, 84000L, Other), (D(2027, 9, 30), Cash, 84000L, Other)],
            result.Events.Select(e => (e.Date, e.AccountId, e.AmountCents, e.SourceId)));
        Assert.All(result.Events, e => Assert.Equal(EventKind.DividendIn, e.Kind));
    }

    [Fact]
    public void Share_income_with_nowhere_to_go_is_reinvested()
    {
        var result = Run(D(2027, 1, 1), D(2027, 9, 30), AccountType.Shares, 4200000, new GrowthTerms(600, 400));

        Assert.Equal([84842, 89168], result.Amounts(EventKind.DividendIn, Other));
        Assert.Equal(4570296, result.BalanceOn(Other, D(2027, 9, 30)));
    }

    // By hand: $10,000.00 at 4% is 30 x $1.0959 = $32.88 for November, and a 1% bonus $8.22 more. December is 31 nights of $10,032.88
    // or $10,041.10, and 17 more of the $500.00 that came on the 15th: at 4% $35.02, and at 5%
    // $43.77 or $43.80.
    [Theory]
    [InlineData(BonusRule.Never, 0, 32_88, 35_02)]
    [InlineData(BonusRule.Always, 0, 41_10, 43_80)]
    [InlineData(BonusRule.WhenBalanceGrew, 0, 32_88, 43_77)]      // not in November, which nothing came in; in December
    [InlineData(BonusRule.WhenBalanceGrew, 1, 41_10, 43_80)]      // a cent on 10 November is growth
    public void Savings_are_paid_what_their_records_lack(BonusRule rule, long came, long november, long december)
    {
        var start = D(2026, 12, 31);
        var savings = Account(Other, AccountType.Savings, 1_000_000, new SavingsTerms([new(D(2026, 1, 1), 400)], 100, rule)) with
        {
            Known = new(D(2026, 11, 16), came == 0 ? [] : [new(D(2026, 11, 10), came)], [new(D(2026, 12, 15), 50_000)], 5),
        };

        var result = Forecaster.Run(Of(start, start, savings) with { Flows = [Flow(FlowKind.Income, 50_000, Once(start), Other) with { CaughtUp = true }] });

        AssertAddsUp(result);
        Assert.Equal([november, december], result.Amounts(EventKind.InterestEarned));
    }
}
