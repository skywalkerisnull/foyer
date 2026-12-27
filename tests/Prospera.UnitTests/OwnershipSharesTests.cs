using Prospera.Server.Accounts;

namespace Prospera.UnitTests;

public class OwnershipSharesTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid First = Guid.NewGuid();
    private static readonly Guid Second = Guid.NewGuid();
    private static readonly Guid Third = Guid.NewGuid();

    // Listed latest first, so the order given can't be what decides.
    private static readonly Share[] Halves = [new(Second, 5000, Start.AddDays(1)), new(First, 5000, Start)];
    private static readonly Share[] Thirds = [new(Third, 3334, Start.AddDays(2)), new(Second, 3333, Start.AddDays(1)), new(First, 3333, Start)];

    [Theory]
    [InlineData(101, 51, 50)]
    [InlineData(-101, -51, -50)]
    [InlineData(1, 1, 0)]
    [InlineData(-1, -1, 0)]
    [InlineData(0, 0, 0)]
    public void Equal_shares_leave_the_odd_cent_to_the_earliest_person(long cents, long first, long second)
    {
        var parts = OwnershipShares.Split(cents, Halves);

        Assert.Equal(first, parts[First]);
        Assert.Equal(second, parts[Second]);
    }

    [Theory]
    [InlineData(100, 33, 33, 34)]
    [InlineData(1, 0, 0, 1)]
    [InlineData(-1, 0, 0, -1)]
    [InlineData(12345677, 4114814, 4114814, 4116049)]
    [InlineData(-12345677, -4114814, -4114814, -4116049)]
    public void Leftover_cents_go_to_the_largest_share(long cents, long first, long second, long third)
    {
        var parts = OwnershipShares.Split(cents, Thirds);

        Assert.Equal(cents, parts.Values.Sum());
        Assert.Equal((first, second, third), (parts[First], parts[Second], parts[Third]));
    }

    [Theory]
    [InlineData(12345)]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void A_sole_owner_has_it_all(long cents) =>
        Assert.Equal(cents, Assert.Single(OwnershipShares.Split(cents, [new Share(First, 10000, Start)])).Value);
}
