using Prospera.Server.Reconciliations;

namespace Prospera.UnitTests;

/// <summary>The figures here are made up and worked out by hand: the difference is the statement less what is ticked.</summary>
public sealed class DifferenceFinderTests
{
    private static readonly DateOnly Closing = new(2026, 11, 30);
    private static int made;

    private static Line Row(int day, long cents, string text = "SHOP", bool ticked = false, bool reconciled = false, int month = 11) =>
        new(new Guid(Interlocked.Increment(ref made), 0, 0, new byte[8]), new(2026, month, day), cents, text, ticked, reconciled);

    private static IReadOnlyList<Hint> Find(long difference, Line[]? lines = null, Line[]? reconciled = null, Line[]? after = null,
        (DateOnly, long)? earlier = null, bool firstTime = false) =>
        DifferenceFinder.Find(new(difference, Closing, lines ?? [], reconciled ?? [], after ?? [], earlier, firstTime, new(2026, 1, 1), 100_000));

    [Fact]
    public void Nothing_to_explain_gives_no_hints()
    {
        Assert.Empty(Find(0, [Row(3, -500), Row(3, -500)], earlier: (new(2026, 10, 31), 700), firstTime: true));
    }

    [Fact]
    public void An_unticked_transaction_that_is_the_whole_difference()
    {
        // The statement is 45.00 lower than the ticks, and a payment of 45.00 is still unticked.
        var fee = Row(12, -4_500, "FEE");
        var hint = Assert.Single(Find(-4_500, [fee, Row(13, -800, "OTHER")]));
        Assert.Equal((HintType.TickExact, fee), (hint.Type, hint.Line));
    }

    [Fact]
    public void A_ticked_transaction_that_shouldnt_be()
    {
        // Ticked money out of 30.00 that isn't on the statement leaves the statement 30.00 higher.
        var extra = Row(12, -3_000, "EXTRA", ticked: true);
        var hint = Assert.Single(Find(3_000, [extra]));
        Assert.Equal((HintType.UntickExact, extra), (hint.Type, hint.Line));
    }

    [Fact]
    public void A_ticked_one_the_wrong_way_round_is_out_by_twice_itself()
    {
        // Entered as -20.00 but the statement has +20.00: the statement is 40.00 higher.
        var refund = Row(12, -2_000, "REFUND", ticked: true);
        var hint = Assert.Single(Find(4_000, [refund]));
        Assert.Equal((HintType.WrongSign, refund), (hint.Type, hint.Line));
    }

    [Fact]
    public void An_unticked_one_that_would_fit_the_other_way_round()
    {
        var refund = Row(12, -2_000, "REFUND");
        var hint = Assert.Single(Find(2_000, [refund]));
        Assert.Equal((HintType.WrongSign, refund), (hint.Type, hint.Line));
    }

    [Fact]
    public void The_same_amount_and_description_a_few_days_apart_is_offered_as_a_repeat()
    {
        var (first, second) = (Row(10, -1_250, "CAFE", ticked: true), Row(13, -1_250, "CAFE", ticked: true));
        // Four days on is not a repeat, and nor is another description.
        var hints = Find(999, [second, first, Row(17, -1_250, "CAFE", ticked: true), Row(10, -1_250, "BAKERY", ticked: true)]);
        var hint = Assert.Single(hints);
        Assert.Equal((HintType.Repeat, first, second), (hint.Type, hint.Line, hint.Other));
    }

    [Fact]
    public void A_repeat_of_one_already_reconciled_counts_but_two_reconciled_ones_dont()
    {
        var old = Row(10, -700, "RENT", reconciled: true);
        var late = Row(10, -700, "RENT");
        var hints = Find(1, [late], reconciled: [old, Row(2, -100, "A", reconciled: true), Row(2, -100, "A", reconciled: true)]);
        var hint = Assert.Single(hints);
        Assert.Equal(HintType.Repeat, hint.Type);
        Assert.Equal([old.Id, late.Id], new[] { hint.Line!.Id, hint.Other!.Id }.Order());
    }

    [Fact]
    public void Repeats_the_size_of_the_difference_come_first_and_there_are_at_most_three()
    {
        var lines = new List<Line>();
        foreach (var (day, cents) in new[] { (20, -100), (21, -200), (22, -300), (23, -400), (5, -5_000) })
        {
            lines.Add(Row(day, cents, $"SHOP {cents}", ticked: true));
            lines.Add(Row(day, cents, $"SHOP {cents}", ticked: true));
        }

        var hints = Find(5_000, [.. lines]).Where(h => h.Type == HintType.Repeat).ToList();
        Assert.Equal([-5_000, -400, -300], hints.Select(h => h.Line!.Cents));
    }

    [Fact]
    public void A_transaction_just_after_the_statement_date()
    {
        var next = Row(2, -6_000, "LATE", month: 12);
        // Six days after is too late, and another amount doesn't count.
        var hint = Assert.Single(Find(-6_000, after: [next, Row(6, -6_000, month: 12), Row(1, -6_001, month: 12)]));
        Assert.Equal((HintType.JustAfter, next), (hint.Type, hint.Line));
    }

    [Fact]
    public void The_earlier_statement_that_stopped_agreeing_is_named()
    {
        var hint = Assert.Single(Find(500, earlier: (new(2026, 9, 30), 500)));
        Assert.Equal((HintType.EarlierStatement, new DateOnly(2026, 9, 30), 500L), (hint.Type, hint.Date!.Value, hint.Cents));
    }

    [Fact]
    public void The_first_time_with_everything_ticked_the_opening_balance_is_suggested()
    {
        // It opened with 1,000.00; the statement is 12.34 higher, so it would have had to open with 1,012.34.
        var hint = Assert.Single(Find(1_234, [Row(3, -500, ticked: true)], firstTime: true));
        Assert.Equal((HintType.OpeningBalance, new DateOnly(2026, 1, 1), 101_234L), (hint.Type, hint.Date!.Value, hint.Cents));
    }

    [Fact]
    public void The_opening_balance_isnt_blamed_while_things_are_unticked_or_after_a_reconciliation()
    {
        Assert.Empty(Find(1_234, [Row(3, -500)], firstTime: true));
        Assert.Empty(Find(1_234, [Row(3, -500, ticked: true)]));
        // Unless an earlier check was already out by just this much.
        Assert.Contains(Find(1_234, [Row(3, -500)], earlier: (new(2026, 5, 31), 1_234), firstTime: true), h => h.Type == HintType.OpeningBalance);
    }

    [Fact]
    public void Thousands_of_transactions_are_quick()
    {
        var lines = Enumerable.Range(0, 20_000).Select(i => Row(1 + (i % 28), -(100 + (i % 900)), $"SHOP {i % 50}", ticked: i % 2 == 0)).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var hints = Find(-101, lines);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        Assert.Equal(DifferenceFinder.Most, hints.Count(h => h.Type == HintType.TickExact));
    }
}
