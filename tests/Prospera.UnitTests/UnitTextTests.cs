using Prospera.Server.Web;

namespace Prospera.UnitTests;

public sealed class UnitTextTests
{
    [Theory]
    [InlineData("120", 120_00000000L)]
    [InlineData(" 1,120.5 ", 1120_50000000L)]
    [InlineData("0.00000001", 1L)]
    [InlineData("0", 0L)]
    public void Units_are_read(string text, long expected)
    {
        Assert.True(UnitText.TryUnits(text, out var units));
        Assert.Equal(expected, units);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("1.123456789")]
    [InlineData("1,20")]
    [InlineData("1e3")]
    [InlineData("99999999999999999999")]
    public void Anything_else_is_not(string text) => Assert.False(UnitText.TryUnits(text, out _));

    [Fact]
    public void Prices_are_read_and_written()
    {
        Assert.True(UnitText.TryPrice("$98.765", out var micros));
        Assert.Equal(98_765_000, micros);
        Assert.Equal(("$98.765", "$1,250.00", "$0.0023"), (UnitText.Price(micros), UnitText.Price(1_250_000_000), UnitText.Price(2_300)));
        Assert.False(UnitText.TryPrice("1.2345678", out _));
        Assert.Equal(("1,120.5", "\u22123", "1120.5"), (UnitText.Units(1120_50000000), UnitText.Units(-3_00000000), UnitText.UnitsForInput(1120_50000000)));
    }
}
