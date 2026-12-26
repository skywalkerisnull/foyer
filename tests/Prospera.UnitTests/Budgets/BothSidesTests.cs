using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>Payments marked on both accounts, with figures worked out by hand.</summary>
public class BothSidesTests
{
    private static readonly Guid Joint = Guid.NewGuid(), Sam = Guid.NewGuid();

    private static CrossingSide On(int day, long cents) => new(Guid.NewGuid(), new DateOnly(2026, 12, 1).AddDays(day - 1), cents);

    private static long[] Join(CrossingSide[] outs, CrossingSide[] ins) => [.. BothSides.Join(Joint, Sam, outs, ins).Select(c => c.Cents)];

    [Fact]
    public void One_that_arrives_in_two_is_one() => Assert.Equal([2000_00], Join([On(1, 2000_00)], [On(2, 1500_00), On(3, 500_00)]));

    [Fact]
    public void Two_that_arrive_as_one_are_as_much_as_arrived() => Assert.Equal([700_00, 300_00], Join([On(1, 700_00), On(2, 300_00)], [On(3, 1000_00)]));

    [Fact]
    public void A_little_less_that_arrives_is_a_fee_and_pays_nothing_back()
    {
        var crossing = Assert.Single(BothSides.Join(Joint, Sam, [On(14, 1010_00)], [On(15, 1000_00)]));

        Assert.Equal((1000_00, 10_00), (crossing.Cents, crossing.FeeCents));
    }

    [Fact]
    public void Much_less_is_still_to_arrive() => Assert.Equal([2000_00], Join([On(1, 2000_00)], [On(2, 1500_00)]));

    [Fact]
    public void More_that_arrives_than_left_counts_too() => Assert.Equal([1500_00, 500_00], Join([On(1, 1500_00)], [On(2, 2000_00)]));

    [Fact]
    public void Over_ten_days_apart_they_are_two()
    {
        Assert.Equal([100_00], Join([On(1, 100_00)], [On(11, 100_00)]));
        Assert.Equal([100_00, 100_00], Join([On(1, 100_00)], [On(12, 100_00)]));
    }

    [Fact]
    public void Weekly_payments_of_one_amount_each_have_their_own_other_side()
    {
        // The last one hasn't arrived.
        var (outs, ins) = (new[] { On(1, 250_00), On(8, 250_00), On(15, 250_00) }, new[] { On(2, 250_00), On(9, 250_00) });

        var crossings = BothSides.Join(Joint, Sam, outs, ins);

        Assert.Equal([1, 1, 0], crossings.Select(c => c.In.Count));
        Assert.Equal(750_00, crossings.Sum(c => c.Cents));
    }

    [Fact]
    public void One_side_alone_counts_as_it_did()
    {
        Assert.Equal([80_00], Join([On(1, 80_00)], []));
        Assert.Equal([80_00], Join([], [On(1, 80_00)]));
    }

    [Fact]
    public void What_was_paid_back_is_the_same_from_both_accounts()
    {
        var (sent, first, second) = (On(1, 2000_00), On(2, 1500_00), On(3, 500_00));

        // Only $1,800.00 of it was owed.
        var owing = new Owing([], [new(new(2026, 11, 20), Joint, Sam, 1800_00)], BothSides.Join(Joint, Sam, [sent], [first, second]));

        Assert.Equal((1800_00, 1500_00, 300_00), (owing.PaidBack(sent.Id), owing.PaidBack(first.Id), owing.PaidBack(second.Id)));
        Assert.Equal(0, owing.Owes(Joint, Sam, new(2026, 12, 31)));
    }
}
