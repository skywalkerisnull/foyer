using Prospera.Server.Forecasts;

namespace Prospera.UnitTests;

public class OneOffsTests
{
    private static long[] Big(int weeks, params long[] cents)
    {
        var payments = cents.Select(c => (Id: Guid.NewGuid(), c)).ToList();
        return [.. OneOffs.Big(payments, weeks).Select(p => p.Cents)];
    }

    [Fact]
    public void One_is_more_than_four_weeks_of_the_rest()
    {
        // $13,000.00 of the rest over 13 weeks is $4,000.00 in four of them.
        long[] rest = [.. Enumerable.Repeat(100_00L, 130)];
        Assert.Empty(Big(13, [.. rest, 4_000_00]));
        Assert.Equal([4_000_01], Big(13, [.. rest, 4_000_01]));
    }

    [Fact]
    public void One_that_is_small_never_is()
    {
        Assert.Empty(Big(13, 999_99));
        Assert.Equal([1_000_00], Big(13, 1_000_00));
    }

    [Fact]
    public void Two_large_ones_do_not_hide_each_other() => Assert.Equal([30_000_00, 40_000_00], Big(13, 30_000_00, 40_000_00, 1_000_00, 2_000_00));

    [Theory]
    [InlineData(-30_000_00, "ANY MOTORS 1234", true)]
    [InlineData(-15_000_00, "ANY MOTORS 03/11 REF9", true)]
    [InlineData(-14_999_99, "ANY MOTORS 1234", false)] // under half its size
    [InlineData(30_000_00, "ANY MOTORS 1234", false)] // the other way
    [InlineData(-30_000_00, "OTHER MOTORS 1234", false)]
    public void It_is_alike_by_its_words_and_size(long cents, string text, bool expected) =>
        Assert.Equal(expected, OneOffs.IsLike(-30_000_00, "ANY MOTORS 9876", cents, text));
}
