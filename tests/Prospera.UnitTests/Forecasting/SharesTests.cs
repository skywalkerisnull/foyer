using Prospera.Forecasting;
using Prospera.Server.Accounts;

namespace Prospera.UnitTests.Forecasting;

public class SharesTests
{
    private static readonly Guid First = new("00000000-0000-0000-0000-0000000000f1");
    private static readonly Guid Second = new("00000000-0000-0000-0000-0000000000f2");
    private static readonly Guid Third = new("00000000-0000-0000-0000-0000000000f3");

    [Fact]
    public void The_odd_cent_goes_to_the_earlier_created_owner()
    {
        var parts = Shares.Split(-1414625, [new(Second, 5000, 2), new(First, 5000, 1)]);

        Assert.Equal((-707313, -707312), (parts[First], parts[Second]));
    }

    [Theory]
    [InlineData(101, 5000, 5000, 0)]
    [InlineData(-101, 5000, 5000, 0)]
    [InlineData(1, 5000, 5000, 0)]
    [InlineData(-1, 5000, 5000, 0)]
    [InlineData(0, 5000, 5000, 0)]
    [InlineData(100, 3333, 3333, 3334)]
    [InlineData(1, 3333, 3333, 3334)]
    [InlineData(-1, 3333, 3333, 3334)]
    [InlineData(12345677, 3333, 3333, 3334)]
    [InlineData(-12345677, 3333, 3333, 3334)]
    [InlineData(long.MaxValue, 10000, 0, 0)]
    [InlineData(-1414625, 7000, 2999, 1)]
    public void Splits_as_the_accounts_do(long cents, int first, int second, int third)
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var expected = OwnershipShares.Split(cents,
            [new(Third, third, start.AddDays(2)), new(Second, second, start.AddDays(1)), new(First, first, start)]);
        var actual = Shares.Split(cents, [new(Third, third, 3), new(Second, second, 2), new(First, first, 1)]);

        Assert.Equal(expected.OrderBy(p => p.Key), actual.OrderBy(p => p.Key));
        Assert.Equal(cents, actual.Values.Sum());
    }

    [Fact]
    public void Nobody_owns_nothing() => Assert.Empty(Shares.Split(100, []));
}
