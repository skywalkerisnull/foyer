using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

public class TransferMatcherTests
{
    private static readonly Guid Everyday = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();

    private static Candidate Row(Guid account, int day, long cents) => new(Guid.NewGuid(), account, new DateOnly(2026, 2, day), cents);

    [Theory]
    [InlineData(10, 13)]
    [InlineData(13, 10)]
    [InlineData(10, 10)]
    public void Opposite_amounts_up_to_three_days_apart_pair(int outDay, int inDay)
    {
        var (paid, received) = (Row(Everyday, outDay, -500), Row(Savings, inDay, 500));

        Assert.Equal([new Suggestion(paid.Id, received.Id, true)], TransferMatcher.Suggest([received, paid]));
    }

    [Fact]
    public void Four_days_apart_or_unequal_do_not_pair()
    {
        Assert.Empty(TransferMatcher.Suggest([Row(Everyday, 10, -500), Row(Savings, 14, 500), Row(Savings, 6, 500), Row(Savings, 10, 501), Row(Savings, 10, -500)]));
        Assert.Empty(TransferMatcher.Suggest([Row(Everyday, 10, 0), Row(Savings, 10, 0)]));
    }

    [Fact]
    public void One_account_never_pairs_with_itself() =>
        Assert.Empty(TransferMatcher.Suggest([Row(Everyday, 10, -500), Row(Everyday, 10, 500)]));

    [Fact]
    public void One_out_with_two_possible_ins_is_ambiguous_both_times()
    {
        var paid = Row(Everyday, 10, -500);
        var (first, second) = (Row(Savings, 10, 500), Row(Savings, 12, 500));
        var (otherOut, otherIn) = (Row(Everyday, 10, -700), Row(Savings, 10, 700));

        var suggestions = TransferMatcher.Suggest([paid, first, second, otherOut, otherIn]);

        Assert.Equal(3, suggestions.Count);
        Assert.Contains(new Suggestion(paid.Id, first.Id, false), suggestions);
        Assert.Contains(new Suggestion(paid.Id, second.Id, false), suggestions);
        Assert.Contains(new Suggestion(otherOut.Id, otherIn.Id, true), suggestions);
    }

    [Fact]
    public void An_in_wanted_by_two_outs_makes_a_whole_chain_ambiguous()
    {
        var (first, second) = (Row(Everyday, 10, -500), Row(Everyday, 14, -500));
        var received = Row(Savings, 12, 500);

        Assert.All(TransferMatcher.Suggest([first, second, received]), s => Assert.False(s.Unambiguous));
    }
}
