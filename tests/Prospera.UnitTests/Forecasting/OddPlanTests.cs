using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

public class OddPlanTests
{
    /// <summary>One of everything, with the given opening balances multiplied.</summary>
    private static Plan Everything(DateOnly start, DateOnly end, long times = 1)
    {
        var loan = new LoanTerms([new(start, 600)], RepaymentType.PrincipalAndInterest, null, start.AddYears(5), new(Frequency.Fortnightly, start), 0, Cash, [Id(12)]);
        return new(start, end, People,
            [
                Account(Cash, AccountType.Cash, 1000000 * times, owners: Halves),
                Account(Id(12), AccountType.Offset, 500000 * times),
                Account(Id(13), AccountType.Savings, 2000000 * times, new SavingsTerms([new(start, 475)], 100, BonusRule.WhenBalanceGrew), Halves),
                Account(Id(14), AccountType.Card, -100000 * times, new CardTerms(2099, 31, 14, false, 20000, Cash)),
                Account(Id(15), AccountType.Card, -100000 * times, new CardTerms(2099, 29, 29, true, 0, Cash)),
                Account(Loan, AccountType.Loan, -30000000 * times, loan, Halves),
                Account(Id(16), AccountType.Super, 1000000 * times, new GrowthTerms(600)),
                Account(Id(17), AccountType.Shares, 1000000 * times, new GrowthTerms(600, 400)),
                Account(Id(18), AccountType.Property, 80000000 * times, new GrowthTerms(300), Halves),
            ],
            [new(Id(50), Ann, "Salary", Cash, 11800000, new(Frequency.Monthly, start), null, 10000, Id(16))],
            [Flow(FlowKind.Income, 56000, new(Frequency.Weekly, start), id: 101) with { Tax = FlowTax.RentalIncome, RentalId = Id(60), Index = Indexation.Inflation }],
            [new(Id(102), "Groceries", Cash, 37000)], [new(Id(60), Id(18), Loan, 520000)], new(Usual.Rises));
    }

    [Fact]
    public void A_run_from_a_leap_day()
    {
        var result = Forecaster.Run(Everything(D(2028, 2, 29), D(2033, 3, 31)));

        AssertAddsUp(result);
        // Monthly from the 29th: on the 28th only in the Februaries that have no 29th.
        Assert.Equal([D(2028, 2, 29), D(2028, 3, 29), D(2029, 2, 28), D(2029, 3, 29), D(2032, 2, 29), D(2033, 2, 28)],
            result.Events.Where(e => e.Kind == EventKind.PayIn && (e.Date.Month == 2 || (e.Date.Month == 3 && e.Date.Year < 2030))).Select(e => e.Date)
                .Where(d => d.Year is 2028 or 2029 or 2032 || (d.Year == 2033 && d.Month == 2)));
        Assert.All(MonthSeries.From(result), m => Assert.Equal(m.NetWorthCents, m.NetWorthByPerson.Values.Sum()));
    }

    [Fact]
    public void A_run_of_one_day_and_one_that_ends_before_it_starts()
    {
        AssertAddsUp(Forecaster.Run(Everything(D(2027, 6, 30), D(2027, 6, 30))));
        Assert.Contains("ends before it starts", Assert.Throws<ArgumentException>(() => Forecaster.Run(Everything(D(2027, 6, 30), D(2027, 6, 29)))).Message);
    }

    [Fact]
    public void Everything_closed_and_empty()
    {
        var plan = Everything(D(2027, 1, 1), D(2029, 12, 31), times: 0) with { Pays = [], Flows = [], Spending = [], Rentals = [] };

        var result = Forecaster.Run(plan);

        Assert.Empty(result.Events);
        Assert.Empty(result.TaxYears);
        Assert.Empty(result.Warnings);
        Assert.Empty(Comparison.Summarise(result, result).DebtClearedOn);
    }

    [Fact]
    public void Very_large_balances_are_exact()
    {
        // $10 billion at 4.75% for the 30 days of April.
        var plan = Of(D(2027, 4, 1), D(2027, 4, 30), Account(Other, AccountType.Savings, 1_000_000_000_000, new SavingsTerms([new(D(2027, 1, 1), 475)])));
        Assert.Equal([3904109589], Forecaster.Run(plan).Amounts(EventKind.InterestEarned));

        AssertAddsUp(Forecaster.Run(Everything(D(2027, 1, 1), D(2032, 12, 31), times: 10_000)));
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void Balances_past_what_can_be_counted_are_refused_not_wrong(long opening)
    {
        AccountTerms[] terms = [new SavingsTerms([new(D(2027, 1, 1), 475)]), new GrowthTerms(600),
            new LoanTerms([new(D(2027, 1, 1), 600)], RepaymentType.PrincipalAndInterest, null, D(2057, 1, 1), Monthly(D(2027, 1, 1)), 0, Cash, [])];

        var refused = 0;
        foreach (var each in terms)
        {
            var plan = Of(D(2027, 1, 1), D(2027, 2, 28), Account(Cash, AccountType.Cash, 0), Account(Other, AccountType.Savings, opening, each));
            try
            {
                AssertAddsUp(Forecaster.Run(plan));
            }
            catch (ArgumentException refusal)
            {
                Assert.Contains("too large", refusal.Message);
                refused++;
            }
        }

        Assert.True(refused > 0);
    }
}
