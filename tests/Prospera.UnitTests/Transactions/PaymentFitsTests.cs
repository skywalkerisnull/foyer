using System.Diagnostics;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Transactions;

/// <summary>Every figure expected here was worked out by hand.</summary>
public class PaymentFitsTests
{
    private static FitCandidate Bought(int day, long cents, bool theirs = false) => new(new Guid(day, 0, 0, new byte[8]), new DateOnly(2026, 12, 1).AddDays(day), cents, theirs);

    private static long[] Cents(IEnumerable<FitCandidate> set) => [.. set.Select(c => c.Cents)];

    [Fact]
    public void The_only_set_is_found()
    {
        // 86.20 + 64.90 + 61.37 = 212.47, the design's example.
        var found = PaymentFits.Find(212_47, [Bought(1, 86_20), Bought(2, 64_90), Bought(3, 61_37), Bought(4, 18_50), Bought(5, 42_00), Bought(6, 129_95)]);

        Assert.Equal([86_20, 64_90, 61_37], Cents(found.Only!));
        Assert.Equal((1, true), (found.Count, found.Finished));
    }

    [Fact]
    public void Two_the_same_amount_are_two_sets_and_neighbours_come_first()
    {
        // 50 + 30, with either of the two 30s.
        var found = PaymentFits.Find(80_00, [Bought(1, 30_00), Bought(5, 12_34), Bought(8, 50_00), Bought(9, 30_00)]);

        Assert.Null(found.Only);
        Assert.Equal(2, found.Count);
        Assert.Equal([8, 9], found.Sets[0].Select(c => c.Date.Day - 1));
    }

    [Fact]
    public void What_is_already_that_budgets_comes_before_neighbours()
    {
        var found = PaymentFits.Find(80_00, [Bought(1, 30_00, theirs: true), Bought(5, 12_34), Bought(8, 50_00, theirs: true), Bought(9, 30_00)]);

        Assert.Equal([1, 8], found.Sets[0].Select(c => c.Date.Day - 1));
    }

    [Fact]
    public void A_refund_takes_some_off()
    {
        // 90.00 - 25.50 = 64.50. Neither purchase alone, nor both, comes to it.
        var found = PaymentFits.Find(64_50, [Bought(1, 90_00), Bought(2, -25_50), Bought(3, 41_00)]);

        Assert.Equal([90_00, -25_50], Cents(found.Only!));
    }

    [Fact]
    public void Nothing_fits()
    {
        var found = PaymentFits.Find(10_00, [Bought(1, 9_99), Bought(2, 25_00)]);

        Assert.Equal((0, true), (found.Count, found.Finished));
        Assert.Empty(found.Sets);
        Assert.Empty(PaymentFits.Find(10_00, []).Sets);
    }

    [Fact]
    public void Every_answer_agrees_with_trying_each_set()
    {
        var random = new Random(20261227);
        for (var round = 0; round < 200; round++)
        {
            var items = Enumerable.Range(0, 9).Select(i => Bought(i, random.Next(4) == 0 ? -random.Next(1, 12) : random.Next(1, 25))).ToArray();
            var payment = random.Next(1, 60);
            var tried = Enumerable.Range(0, 1 << items.Length).Count(set => items.Where((_, i) => (set >> i & 1) == 1).Sum(c => c.Cents) == payment);

            var found = PaymentFits.Find(payment, items);

            Assert.Equal(Math.Min(PaymentFits.CountMost, tried), found.Count);
            Assert.Equal(Math.Min(PaymentFits.SetsMost, tried), found.Sets.Count);
            Assert.All(found.Sets, s => Assert.Equal(payment, s.Sum(c => c.Cents)));
        }
    }

    [Fact]
    public void Sixty_purchases_and_the_largest_payment_stay_within_bounds_and_never_count_as_the_only_set()
    {
        var random = new Random(7);
        // About $900.00 each, so that forty of them can come to $20,000.00 in very many ways.
        FitCandidate[] items = [.. Enumerable.Range(0, 60).Select(i => Bought(i, random.Next(5_00, 1800_00)))];
        PaymentFits.Find(1_00, items);
        var (before, clock) = (GC.GetAllocatedBytesForCurrentThread(), Stopwatch.StartNew());

        var found = PaymentFits.Find(PaymentFits.CentsMost, items);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"It took {clock.Elapsed}.");
        // Forty-one rows of 2 million bits, and one of as many bytes, are under 13 MB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20_000_000);
        Assert.False(found.Finished);
        Assert.Null(found.Only);
        Assert.Equal(PaymentFits.SetsMost, found.Sets.Count);

        // One that fits exactly among sixty isn't taken for the only one either: twenty weren't looked at.
        Assert.Null(PaymentFits.Find(items[^1].Cents, items).Only);
        // Over the ceiling nothing is looked for.
        Assert.False(PaymentFits.Find(PaymentFits.CentsMost + 1, items).Finished);
    }

    /// <summary>
    /// Payments that weren't for any set of what is on the card: something off it, or for older purchases. In whole cents or ending as prices do, as the
    /// purchases also do in half of the households. Fewer than 1 in 100 may settle at any number of purchases.
    /// </summary>
    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(14)]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(40)]
    public void A_payment_that_was_for_no_set_hardly_ever_settles(int purchases)
    {
        const int Tries = 1200;
        var random = new Random(purchases);
        var settled = 0;
        for (var i = 0; i < Tries; i++)
        {
            var prices = i % 2 == 0;
            FitCandidate[] items = [.. Enumerable.Range(0, purchases).Select(day => Bought(day % 14, Amount(3, 180, prices)) with { Id = Guid.NewGuid() })];
            var most = (int)Math.Min(1_500, items.Sum(c => c.Cents) / 100);
            var paid = (i % 3) switch { 0 => Amount(20, most, prices), 1 => Amount(20, most, false), _ => random.Next(2, Math.Max(3, most / 10)) * 10_00L };
            if (Settles(paid, items)) settled++;
        }

        Assert.True(settled * 100 < Tries, $"{settled} of {Tries} settled.");

        long Amount(int from, int to, bool price) => (random.Next(from, Math.Max(from + 1, to)) * 100L) + (price ? new[] { 0, 0, 50, 95, 99 }[random.Next(5)] : random.Next(100));
    }

    private static bool Settles(long paid, IReadOnlyCollection<FitCandidate> items) => PaymentFits.Find(paid, items) is { Only: not null, Unlikely: true } && paid % 10_00 != 0;

    /// <summary>
    /// The six can make 63 totals, 19 of them from $169.98 to $254.96, which are 8,499 amounts: 1 in 447. Of the 85 that end in 47 cents, $254.47 is the only other.
    /// </summary>
    [Fact]
    public void Few_purchases_make_so_few_totals_that_one_is_hardly_there_by_chance()
    {
        FitCandidate[] six = [Bought(1, 86_20), Bought(3, 64_90), Bought(4, 61_37), Bought(5, 18_50), Bought(7, 42_00), Bought(9, 129_95)];

        Assert.True(Settles(212_47, six));
        // Of whole dollars alone, one total in a few is the payment's by chance.
        FitCandidate[] whole = [Bought(1, 59_00), Bought(2, 47_00), Bought(3, 31_00), Bought(4, 83_00)];
        Assert.NotNull(PaymentFits.Find(106_00, whole).Only);
        Assert.False(Settles(106_00, whole));
    }
}
