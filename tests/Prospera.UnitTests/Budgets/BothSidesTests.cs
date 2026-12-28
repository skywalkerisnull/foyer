using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>Payments marked on both accounts, with figures worked out by hand, and what must hold whatever was marked.</summary>
public class BothSidesTests
{
    private static readonly Guid Everyday = Guid.NewGuid(), Card = Guid.NewGuid(), Second = Guid.NewGuid();

    private static MarkedSide Out(int day, long cents, Guid? to = null) => new(Guid.NewGuid(), new DateOnly(2026, 12, 1).AddDays(day - 1), cents, Everyday, to ?? Card, false);
    private static MarkedSide In(int day, long cents, Guid? to = null) => Out(day, cents, to) with { Arrived = true };
    private static long[] Join(params MarkedSide[] sides) => [.. BothSides.Join(sides, Usual.Transfers).Select(m => m.Cents)];

    [Fact]
    public void One_that_arrives_in_two_is_one() => Assert.Equal([2000_00], Join(Out(1, 2000_00), In(2, 1500_00), In(3, 500_00)));

    [Fact]
    public void Two_that_arrive_as_one_are_as_much_as_arrived() => Assert.Equal(1000_00, Join(Out(1, 700_00), Out(2, 300_00), In(3, 1000_00)).Sum());

    [Fact]
    public void A_little_less_that_arrives_is_a_fee()
    {
        var move = Assert.Single(BothSides.Join([Out(14, 1010_00), In(15, 1000_00)], Usual.Transfers));

        Assert.Equal((1000_00, 10_00, 0), (move.Cents, move.FeeCents, move.WaitingCents));
    }

    [Fact]
    public void Much_less_is_still_to_arrive()
    {
        var move = Assert.Single(BothSides.Join([Out(1, 2000_00), In(2, 1500_00)], Usual.Transfers));

        Assert.Equal((2000_00, 0, 500_00), (move.Cents, move.FeeCents, move.WaitingCents));
    }

    [Fact]
    public void More_that_arrives_than_left_counts_too() => Assert.Equal([1500_00, 500_00], Join(Out(1, 1500_00), In(2, 2000_00)));

    [Fact]
    public void Over_ten_days_later_they_are_two()
    {
        Assert.Equal([100_00], Join(Out(1, 100_00), In(11, 100_00)));
        Assert.Equal([100_00, 100_00], Join(Out(1, 100_00), In(12, 100_00)));
    }

    [Fact]
    public void What_arrived_before_it_left_is_another_one_but_for_a_day()
    {
        Assert.Equal([100_00], Join(Out(5, 100_00), In(4, 100_00)));
        Assert.Equal([100_00, 100_00], Join(Out(5, 100_00), In(3, 100_00)));
    }

    /// <summary>Out on the 1st and the 8th, in on the 5th and the 12th. The 8th is nearer to the 5th than the 1st is, but money doesn't arrive before it leaves.</summary>
    [Fact]
    public void Weekly_payments_that_arrive_four_days_late_are_two() => Assert.Equal([250_00, 250_00], Join(Out(1, 250_00), Out(8, 250_00), In(5, 250_00), In(12, 250_00)));

    [Fact]
    public void Weekly_payments_of_one_amount_each_have_their_own_other_side()
    {
        // The last one hasn't arrived.
        var moves = BothSides.Join([Out(1, 250_00), Out(8, 250_00), Out(15, 250_00), In(2, 250_00), In(9, 250_00)], Usual.Transfers);

        Assert.Equal([1, 1, 0], moves.Select(m => m.Arrived.Count));
        Assert.Equal(750_00, moves.Sum(m => m.Cents));
    }

    /// <summary>$10.00 and $6.00 were kept, both under 1 in 33.</summary>
    [Fact]
    public void Two_with_fees_close_together_are_what_arrived()
    {
        var moves = BothSides.Join([Out(1, 510_00), Out(1, 306_00), In(2, 500_00), In(2, 300_00)], Usual.Transfers);

        Assert.Equal((800_00, 16_00), (moves.Sum(m => m.Cents), moves.Sum(m => m.FeeCents)));
    }

    [Fact]
    public void One_payment_for_two_accounts_is_split_between_them()
    {
        var moves = BothSides.Join([Out(1, 2000_00), In(2, 1500_00), In(2, 500_00, Second)], Usual.Transfers);

        Assert.Equal([(Card, 1500_00, 0), (Second, 500_00, 0)], moves.Select(m => (m.To, m.Cents, m.WaitingCents)));
    }

    /// <summary>$20.00 is under 1 in 33 of it, and is no fee: it arrived as well.</summary>
    [Fact]
    public void A_small_part_that_arrives_apart_isnt_a_fee()
    {
        Assert.Equal((1000_00, 0), Assert.Single(BothSides.Join([Out(1, 1000_00), In(2, 980_00), In(4, 20_00)], Usual.Transfers).Select(m => (m.Cents, m.FeeCents))));
        Assert.Equal([(Card, 980_00, 0), (Second, 20_00, 0)], BothSides.Join([Out(1, 1000_00), In(2, 980_00), In(4, 20_00, Second)], Usual.Transfers).Select(m => (m.To, m.Cents, m.FeeCents)));
    }

    /// <summary>What went to the second card has its own payment, so the first is still waiting for $500.00.</summary>
    [Fact]
    public void An_arrival_elsewhere_with_a_payment_of_its_own_isnt_taken() =>
        Assert.Equal([(Card, 2000_00, 500_00), (Second, 500_00, 0)],
            BothSides.Join([Out(1, 2000_00), In(2, 1500_00), Out(1, 500_00, Second), In(2, 500_00, Second)], Usual.Transfers).OrderByDescending(m => m.Cents).Select(m => (m.To, m.Cents, m.WaitingCents)));

    [Fact]
    public void An_arrival_elsewhere_isnt_taken_when_nothing_reached_the_account_it_was_marked_for() =>
        Assert.Equal([500_00, 500_00], Join(Out(1, 500_00), In(2, 500_00, Second)));

    /// <summary>Less than half of the $1,270.00 has left, so it is another payment.</summary>
    [Fact]
    public void An_arrival_much_larger_than_what_left_isnt_its_other_side()
    {
        Assert.Equal([200_00, 1270_00], Join(Out(1, 200_00), In(10, 1270_00)));
        // What left then belongs to the one that is like it.
        Assert.Equal([200_00, 1270_00], Join(Out(1, 200_00), In(3, 1270_00), In(5, 120_00), In(6, 80_00)));
    }

    /// <summary>Ten years of weekly payments, each a week late, to two cards.</summary>
    [Fact]
    public void Years_of_them_take_a_moment()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sides = Enumerable.Range(0, 520).SelectMany(w => new[] { Out(7 * w, 250_00), In((7 * w) + 7, 250_00), Out((7 * w) + 1, 90_00 + w, Second), In((7 * w) + 9, 90_00 + w, Second) }).ToList();

        Assert.Equal(sides.Where(s => !s.Arrived).Sum(s => s.Cents), BothSides.Join(sides, Usual.Transfers).Sum(m => m.Cents));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"It took {clock.Elapsed}.");
    }

    [Fact]
    public void One_side_alone_counts_as_it_did()
    {
        Assert.Equal([80_00], Join(Out(1, 80_00)));
        Assert.Equal([80_00], Join(In(1, 80_00)));
    }

    /// <summary>
    /// Invented payments whose every side is marked: late, in parts, with fees, over two accounts and several of one amount. However the rows are ordered, what
    /// moved is never more than what left, and never more than what arrived plus what was kept.
    /// </summary>
    [Fact]
    public void Whatever_the_order_no_more_moved_than_left_or_arrived()
    {
        for (var seed = 1; seed <= 3000; seed++)
        {
            var random = new Random(seed);
            var (sides, kept) = (new List<MarkedSide>(), 0L);
            for (var payment = random.Next(1, 9); payment > 0; payment--)
            {
                var (day, to) = (random.Next(1, 40), random.Next(3) == 0 ? Second : Card);
                var cents = random.Next(2) == 0 ? random.Next(1, 5) * 100_00L : random.Next(2_00, 900_00);
                sides.Add(Out(day, cents, to));
                var fee = random.Next(4) == 0 ? random.NextInt64(cents / 33 + 1) : 0;
                kept += fee;
                var part = random.Next(3) == 0 ? random.NextInt64(1, cents - fee) : 0;
                if (part > 0) sides.Add(In(day + random.Next(11), part, random.Next(2) == 0 ? Second : Card));
                sides.Add(In(day + random.Next(11), cents - fee - part, to));
            }

            var (left, arrived) = (sides.Where(s => !s.Arrived).Sum(s => s.Cents), sides.Where(s => s.Arrived).Sum(s => s.Cents));
            var moves = BothSides.Join(sides, Usual.Transfers);
            var moved = moves.Sum(m => m.Cents);
            Assert.True(moved <= left, $"Seed {seed}: {moved} moved and {left} left.");
            Assert.True(moved <= arrived + kept, $"Seed {seed}: {moved} moved, {arrived} arrived and {kept} was kept.");
            if (kept == 0) Assert.Equal(left, moved);
            Whole(sides, moves);

            random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(sides));
            Assert.Equal(moves.Select(Words), BothSides.Join(sides, Usual.Transfers).Select(Words));
        }
    }

    /// <summary>The same with sides that nobody marked, when no such total can be known: each side still counts once.</summary>
    [Fact]
    public void With_sides_missing_each_that_is_there_counts_once()
    {
        for (var seed = 1; seed <= 2000; seed++)
        {
            var random = new Random(seed);
            var sides = Enumerable.Range(0, random.Next(1, 14)).Select(_ => random.Next(2) == 0
                ? Out(random.Next(1, 25), random.Next(1, 6) * 50_00, random.Next(2) == 0 ? Card : Second) : In(random.Next(1, 25), random.Next(1, 6) * 50_00, random.Next(2) == 0 ? Card : Second)).ToList();

            Whole(sides, BothSides.Join(sides, Usual.Transfers));
        }
    }

    /// <summary>Every cent of every side is in one move.</summary>
    private static void Whole(List<MarkedSide> sides, IReadOnlyList<MarkedMove> moves)
    {
        foreach (var side in sides)
        {
            Assert.Equal(side.Cents, side.Arrived ? moves.SelectMany(m => m.Arrived).Where(a => a.Side.Id == side.Id).Sum(a => a.Cents) : moves.Where(m => m.Left?.Id == side.Id).Sum(m => m.Cents + m.FeeCents));
        }

        Assert.All(moves, m => Assert.Equal(m.Cents, m.Arrived.Sum(a => a.Cents) + m.WaitingCents));
    }

    private static string Words(MarkedMove m) => $"{m.Left?.Id} {m.To} {m.Cents} {m.FeeCents} {m.WaitingCents} {string.Join(',', m.Arrived.Select(a => $"{a.Side.Id}:{a.Cents}"))}";
}
