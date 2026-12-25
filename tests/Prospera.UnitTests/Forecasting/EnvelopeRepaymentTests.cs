using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// The expected values are from "GG" of docs/superpowers/plans/2026-12-26-forecast-figures.py.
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
        var terms = new LoanTerms([new(D(2026, 1, 1), 640)], RepaymentType.InterestOnly, D(2028, 1, 1), D(2052, 12, 1), Monthly(Start), 0, Cash, []);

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
    public void A_scenario_sets_what_is_spent_besides_the_repayment()
    {
        var from = D(2027, 6, 7);
        Assert.Equal(20_000, Week(Run(Covering(LoanJ, 50_000_000), new ChangeSpending(Change, Envelope, from, null, 20_000, null)), from));
        // Half of the 30,820 that is left.
        Assert.Equal(15_410, Week(Run(Covering(LoanJ, 50_000_000), new ChangeSpending(Change, Envelope, from, null, null, 5_000)), from));
    }

    [Fact]
    public void Nothing_is_taken_off_once_the_loan_is_cleared()
    {
        // Repaid on 1 January and 1 February, with nothing left after it.
        var result = Run(Covering(LoanJ with { SetRepaymentCents = 400_000 }, 600_000));

        Assert.Equal(7_692, Week(result, D(2027, 1, 4)));
        Assert.Equal(100_000, Week(result, D(2027, 2, 8)));
    }

    [Fact]
    public void A_card_it_covers_is_paid_from_it_too()
    {
        var set = Run(Covering(new CardTerms(0, 1, 15, false, 20_000, Cash), 60_000, AccountType.Card));
        Assert.Equal(95_384, Week(set, D(2027, 1, 4)));
        Assert.Equal(100_000, Week(set, D(2027, 3, 22)));

        // Paid on 15 January, and there is nothing to pay on 15 February.
        var full = Run(Covering(new CardTerms(0, 1, 15, true, 0, Cash), 300_000, AccountType.Card));
        Assert.Equal(30_769, Week(full, D(2027, 1, 18)));
        Assert.Equal(100_000, Week(full, D(2027, 2, 22)));
    }
}
