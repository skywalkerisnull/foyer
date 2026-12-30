using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

// Expected values for loans J and K come from docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py.
public class SummariesTests
{
    private static readonly Guid Offset = Id(5);

    private static ForecastResult LoanJ(DateOnly end, long offset = 0, long set = 0)
    {
        var terms = new LoanTerms([new(D(2027, 1, 1), 600)], RepaymentType.PrincipalAndInterest, null, D(2057, 1, 1), Monthly(D(2027, 2, 1)), set, Cash, [Offset]);
        return Forecaster.Run(Of(D(2027, 1, 1), end, Account(Cash, AccountType.Cash, 1_000_000_00), Account(Loan, AccountType.Loan, -50000000, terms),
            Account(Offset, AccountType.Offset, offset)));
    }

    [Fact]
    public void J_by_month()
    {
        var months = MonthSeries.From(LoanJ(D(2027, 12, 31)));

        Assert.Equal(13, months.Count);
        Assert.Equal((D(2027, 1, 1), -50000000L), (months[0].Date, months[0].Balances[Loan]));
        Assert.Equal((0, 0), (months[0].InterestChargedCents, months[0].MoneyInCents));
        Assert.Equal(D(2027, 1, 31), months[1].Date);
        Assert.Equal((D(2027, 12, 31), 49433367L), (months[^1].Date, months[^1].DebtsCents));
        Assert.Equal(2730903, months.Sum(m => m.InterestChargedCents));
        // The repayments, from February, leave the household's cash; the interest is in them, and is its own figure too.
        Assert.All(months, m => Assert.Equal((m.AssetsCents - m.DebtsCents, 0L, m.Date > D(2027, 1, 31) ? 299776L : 0L), (m.NetWorthCents, m.MoneyInCents, m.MoneyOutCents)));
    }

    [Fact]
    public void The_points_are_the_start_each_month_end_and_the_end()
    {
        DateOnly[] Dates(DateOnly start, DateOnly end) => [.. MonthSeries.From(Forecaster.Run(Of(start, end))).Select(m => m.Date)];

        Assert.Equal([D(2028, 1, 15), D(2028, 1, 31), D(2028, 2, 29), D(2028, 3, 10)], Dates(D(2028, 1, 15), D(2028, 3, 10)));
        Assert.Equal([D(2028, 2, 29), D(2028, 2, 29), D(2028, 3, 31)], Dates(D(2028, 2, 29), D(2028, 3, 31)));   // as it opened, and as it closed
        Assert.Equal([D(2028, 1, 15), D(2028, 1, 15)], Dates(D(2028, 1, 15), D(2028, 1, 15)));
    }

    [Fact]
    public void Money_in_and_out_leave_out_transfers_between_cash_accounts()
    {
        var plan = Of(D(2027, 1, 1), D(2027, 2, 28), Account(Cash, AccountType.Cash, 100000),
            Account(Other, AccountType.Savings, 2000000, new SavingsTerms([new(D(2027, 1, 1), 475)])));
        var result = Forecaster.Run(plan with
        {
            Flows =
            [
                Flow(FlowKind.Income, 30000, Once(D(2027, 1, 1)), id: 101),
                Flow(FlowKind.Transfer, 5000, Once(D(2027, 1, 31)), to: Other, id: 102),
                Flow(FlowKind.Bill, 7000, Once(D(2027, 2, 1)), id: 103),
            ],
            Spending = [new(Id(104), "Groceries", Cash, 700, From: D(2027, 2, 8), To: D(2027, 2, 14))],
        });

        var months = MonthSeries.From(result);

        Assert.True(months[1].InterestEarnedCents > 0);
        Assert.Equal((30000 + months[1].InterestEarnedCents, 0), (months[1].MoneyInCents, months[1].MoneyOutCents));
        Assert.Equal((months[2].InterestEarnedCents, 7700), (months[2].MoneyInCents, months[2].MoneyOutCents));
        Assert.Equal(months[^1].NetWorthCents - months[0].NetWorthCents, months.Sum(m => m.MoneyInCents - m.MoneyOutCents));
    }

    [Fact]
    public void People_always_add_up_to_the_household()
    {
        IReadOnlyList<Owner> thirds = [new(Ann, 3333, 1), new(Ben, 3333, 2), new(Id(9), 3334, 3)];
        var plan = Of(D(2027, 1, 1), D(2028, 12, 31), Account(Cash, AccountType.Cash, 100001, owners: thirds),
            Account(Other, AccountType.Property, 94800000, new GrowthTerms(300), thirds), Account(Loan, AccountType.OtherDebt, -77777, owners: Halves));

        foreach (var month in MonthSeries.From(Forecaster.Run(plan with { Spending = [new(Id(100), "Groceries", Cash, 1234)] })))
        {
            Assert.Equal(month.NetWorthCents, month.NetWorthByPerson.Values.Sum());
            Assert.Equal(month.NetWorthCents, month.Balances.Values.Sum());
        }
    }

    [Fact]
    public void K_against_J()
    {
        var (j, k) = (LoanJ(D(2028, 1, 1)), LoanJ(D(2028, 1, 1), offset: 4000000));

        var (same, other) = (Comparison.Summarise(j, j), Comparison.Summarise(j, k));

        Assert.Equal(246711, same.InterestChargedCents - other.InterestChargedCents);
        Assert.Equal(0, same.NetWorthDifferenceCents);
        Assert.Equal(4000000 + 246711, other.NetWorthDifferenceCents);
        Assert.Equal([new(Loan, null)], other.DebtClearedOn);
        // Everyday money falls by twelve repayments of 299776; the lowest day is the last one's.
        Assert.Equal((100000000 - 12 * 299776, D(2028, 1, 1)), (same.LowestCashCents, same.LowestCashOn));
    }

    [Fact]
    public void Lowest_cash_is_of_all_everyday_and_savings_money_together()
    {
        var plan = Of(D(2027, 1, 1), D(2027, 1, 31), Account(Cash, AccountType.Cash, 1000), Account(Other, AccountType.Savings, 5000), Account(Offset, AccountType.Offset, 200)) with
        {
            Flows =
            [
                Flow(FlowKind.Transfer, 900, Once(D(2027, 1, 3)), to: Other, id: 101),
                Flow(FlowKind.Bill, 50, Once(D(2027, 1, 5)), id: 102),
                Flow(FlowKind.Income, 50, Once(D(2027, 1, 9)), id: 103),
            ],
        };
        var result = Forecaster.Run(plan);

        var summary = Comparison.Summarise(result, result);
        Assert.Equal((6150, D(2027, 1, 5)), (summary.LowestCashCents, summary.LowestCashOn));

        var empty = Forecaster.Run(Of(D(2027, 1, 1), D(2027, 1, 31)));
        Assert.Equal((0, D(2027, 1, 1)), (Comparison.Summarise(empty, empty).LowestCashCents, Comparison.Summarise(empty, empty).LowestCashOn));
    }

    [Fact]
    public void Debts_are_cleared_when_they_stay_cleared()
    {
        var debt = Id(8);
        var plan = Of(D(2027, 1, 1), D(2027, 12, 31), Account(Cash, AccountType.Cash, 100000), Account(debt, AccountType.OtherDebt, -1000),
            Account(Other, AccountType.OtherDebt, 0)) with
        {
            Flows =
            [
                Flow(FlowKind.Transfer, 1000, Once(D(2027, 2, 1)), to: debt, id: 101),
                Flow(FlowKind.Transfer, 500, Once(D(2027, 3, 1)), debt, Cash, 102),
                Flow(FlowKind.Transfer, 500, Once(D(2027, 4, 1)), to: debt, id: 103),
            ],
        };
        var result = Forecaster.Run(plan);

        // One that never owed anything isn't listed.
        Assert.Equal([new(debt, D(2027, 4, 1))], Comparison.Summarise(result, result).DebtClearedOn);
    }

    [Fact]
    public void Tax_settled_is_what_the_run_refunded_or_paid()
    {
        var pay = new Pay(Id(50), Ann, "Salary", Cash, 9200000, new(Frequency.Yearly, D(2026, 9, 1)), 9200000);   // nothing withheld
        ForecastResult To(DateOnly end) => Forecaster.Run(Of(D(2026, 7, 1), end, Account(Cash, AccountType.Cash, 0)) with { Pays = [pay] });

        var (before, after) = (To(D(2027, 10, 30)), To(D(2027, 10, 31)));

        Assert.Equal((0, 1964000), (Comparison.Summarise(before, before).TaxSettledCents, Comparison.Summarise(before, after).TaxSettledCents));
    }
}
