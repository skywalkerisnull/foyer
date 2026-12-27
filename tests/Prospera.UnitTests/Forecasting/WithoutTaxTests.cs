using Prospera.Forecasting;
using static Prospera.UnitTests.Forecasting.Sample;

namespace Prospera.UnitTests.Forecasting;

public sealed class WithoutTaxTests
{
    private static Plan WithTax()
    {
        var plan = Of(D(2027, 1, 1), D(2029, 12, 31), Account(Cash, AccountType.Cash, 10_000_000), Account(Other, AccountType.Property, 50_000_000));
        return plan with
        {
            Rentals = [new(Id(50), Other, null, 1_000_000)],
            Flows =
            [
                Flow(FlowKind.Income, 1_000_000, Monthly(D(2027, 1, 15))) with { Tax = FlowTax.Assessable },
                Flow(FlowKind.Income, 200_000, Monthly(D(2027, 1, 20)), id: 101) with { Tax = FlowTax.RentalIncome, RentalId = Id(50) },
            ],
        };
    }

    [Fact]
    public void Nothing_is_settled_or_warned_about_and_only_the_flows_move_money()
    {
        Assert.Contains(Forecaster.Run(WithTax()).Events, e => e.Kind == EventKind.TaxBill);

        var result = Forecaster.Run(WithTax() with { WithoutTax = true });

        Assert.All(result.Events, e => Assert.Equal(EventKind.IncomeIn, e.Kind));
        Assert.Equal(10_000_000 + (36 * 1_200_000), result.BalanceOn(Cash, D(2029, 12, 31)));
        Assert.Empty(result.TaxYears);
        Assert.Empty(result.Warnings);
        AssertAddsUp(result);
    }
}
