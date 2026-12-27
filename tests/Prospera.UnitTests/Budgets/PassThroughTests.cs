using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

public sealed class PassThroughTests
{
    [Theory]
    [InlineData(1_000_00, 1_000_00, 1_000_00, true)]
    [InlineData(1_000_00, 800_00, 500_00, true)]       // just enough of both
    [InlineData(1_000_00, 799_99, 500_00, false)]      // too much from elsewhere
    [InlineData(1_000_00, 800_00, 499_99, false)]      // more than half is kept
    [InlineData(0, 0, 500_00, false)]                  // only spends what it had
    [InlineData(long.MaxValue, long.MaxValue, long.MaxValue, true)]
    public void Most_of_it_comes_from_the_budgets_and_half_goes_on(long into, long fromBudgets, long passedOn, bool holding) =>
        Assert.Equal(holding, new PassThrough(into, fromBudgets, passedOn).IsHolding);
}
