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

        Assert.Equal([new Suggestion(paid.Id, received.Id, true)], TransferMatcher.Suggest([received, paid], 3));
    }

    [Fact]
    public void One_set_aside_is_the_side_of_a_real_transfer_all_the_same_unless_a_person_set_it_aside()
    {
        var (came, arrived) = (Row(Everyday, 10, 500), Row(Savings, 10, -500));

        Assert.True(Assert.Single(TransferMatcher.Suggest([came with { Passed = true }, arrived], 3)).Unambiguous);
        Assert.False(Assert.Single(TransferMatcher.Suggest([came with { Passed = true, PassedByPerson = true }, arrived], 3)).Unambiguous);
        // A category on what came later says that setting it aside was right.
        Assert.Empty(TransferMatcher.Suggest([came with { Passed = true }, arrived with { Sorted = true }], 3));
        Assert.Single(TransferMatcher.Suggest([came, arrived with { Sorted = true }], 3));
    }

    [Fact]
    public void Four_days_apart_or_unequal_do_not_pair()
    {
        Assert.Empty(TransferMatcher.Suggest([Row(Everyday, 10, -500), Row(Savings, 14, 500), Row(Savings, 6, 500), Row(Savings, 10, 501), Row(Savings, 10, -500)], 3));
        Assert.Empty(TransferMatcher.Suggest([Row(Everyday, 10, 0), Row(Savings, 10, 0)], 3));
    }

    [Fact]
    public void One_account_never_pairs_with_itself() =>
        Assert.Empty(TransferMatcher.Suggest([Row(Everyday, 10, -500), Row(Everyday, 10, 500)], 3));

    [Fact]
    public void One_out_with_two_possible_ins_is_ambiguous_both_times()
    {
        var paid = Row(Everyday, 10, -500);
        var (first, second) = (Row(Savings, 10, 500), Row(Savings, 12, 500));
        var (otherOut, otherIn) = (Row(Everyday, 10, -700), Row(Savings, 10, 700));

        var suggestions = TransferMatcher.Suggest([paid, first, second, otherOut, otherIn], 3);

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

        Assert.All(TransferMatcher.Suggest([first, second, received], 3), s => Assert.False(s.Unambiguous));
    }

    [Fact]
    public void A_link_someone_undid_is_never_clear_nor_open_again()
    {
        var (paid, received) = (Row(Everyday, 10, -500) with { Undone = true }, Row(Savings, 10, 500));

        var suggestion = Assert.Single(TransferMatcher.Suggest([paid, received], 3));

        Assert.Equal((false, true, false), (suggestion.Unambiguous, suggestion.Undone, suggestion.IsOpen));
    }

    [Fact]
    public void One_that_a_person_sorted_on_both_sides_is_not_open()
    {
        var (paid, received) = (Row(Everyday, 10, -500) with { Sorted = true }, Row(Savings, 10, 500));

        Assert.True(Assert.Single(TransferMatcher.Suggest([paid, received], 3)).IsOpen);
        Assert.False(Assert.Single(TransferMatcher.Suggest([paid, received with { Sorted = true }], 3)).IsOpen);
    }

    [Fact]
    public void Suggestions_that_share_a_transaction_are_counted_together()
    {
        // Two out and one in can be one transfer; the pair a week later is another; a bridge joins what was apart.
        var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (x, y, z) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal([1, 1], TransferMatcher.Groups([new(a, x, false), new(b, x, false), new(c, y, true)]).Select(g => g.Count).Order());
        var joined = Assert.Single(TransferMatcher.Groups([new(a, x, false), new(b, y, false), new(c, z, false), new(a, z, false), new(b, x, false), new(d, y, false)]));
        Assert.Equal((4, 3, 3), (joined.Outs.Count, joined.Ins.Count, joined.Count));
    }

    [Theory]
    [InlineData(2, 2, 2)]
    [InlineData(2, 1, 1)]
    [InlineData(1, 2, 1)]
    [InlineData(3, 2, 2)]
    public void As_many_transfers_as_there_can_be_are_taken(int outs, int ins, int most)
    {
        Candidate[] rows = [.. Enumerable.Range(0, outs).Select(i => Row(Everyday, 10 + i, -500)), .. Enumerable.Range(0, ins).Select(i => Row(Savings, 10 + i, 500))];

        var taken = TransferMatcher.Most(TransferMatcher.Suggest(rows, 3));

        Assert.Equal(most, taken.Count);
        Assert.Equal(2 * most, taken.SelectMany(t => new[] { t.OutId, t.InId }).Distinct().Count());
    }

    [Fact]
    public void One_that_can_only_go_to_one_place_goes_there()
    {
        // The 13th can only be for the 16th, which the 14th is nearer to.
        var (early, late, first, second) = (Row(Everyday, 13, -500), Row(Everyday, 14, -500), Row(Savings, 16, 500), Row(Savings, 17, 500));

        Assert.Equal(2, TransferMatcher.Most(TransferMatcher.Suggest([early, late, first, second], 3)).Count);
    }
}
