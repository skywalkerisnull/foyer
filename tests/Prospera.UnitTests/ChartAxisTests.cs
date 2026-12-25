using Prospera.Server.Web.Components.Charts;

namespace Prospera.UnitTests;

public class ChartAxisTests
{
    [Theory]
    [InlineData(0, 684_000_00, 0, 800_000_00, 200_000_00)]
    [InlineData(-418_000_00, 517_000_00, -500_000_00, 1_000_000_00, 500_000_00)]
    [InlineData(500, 500, -100_00, 150_00, 50_00)]
    public void Steps_are_round_and_hold_every_amount(long low, long high, long min, long max, long step) =>
        Assert.Equal(new ChartAxis(min, max, step), ChartAxis.Of(low, high));

    [Theory]
    [InlineData(683_916_80, "$684k")]
    [InlineData(-11_860_00, "\u2212$11.9k")]
    [InlineData(1_250_000_00, "$1.25m")]
    [InlineData(999_999_99, "$1m")]
    [InlineData(0, "$0")]
    public void Amounts_round_to_three_figures(long cents, string text) => Assert.Equal(text, ChartAxis.Rounded(cents));
}
