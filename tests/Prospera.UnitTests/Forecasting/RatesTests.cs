using Prospera.Forecasting;

namespace Prospera.UnitTests.Forecasting;

// Expected values come from docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py, never from the engine.
public class RatesTests
{
    [Theory]
    [InlineData(50000000, 600, 12, 360, 299776)]
    [InlineData(50000000, 600, 26, 780, 138292)]
    [InlineData(3500000, 850, 12, 60, 71808)]
    [InlineData(50000000, 0, 12, 360, 138889)]
    [InlineData(41600000, 640, 12, 300, 278293)]
    public void Repayment_is_the_smallest_that_clears_the_loan(long owed, int rateBp, int perYear, int left, long expected) =>
        Assert.Equal(expected, Rates.Repayment(owed, rateBp, perYear, left));

    [Theory]
    [InlineData(100000, 1200, 12, 1, 101000)]     // exactly 1% for one month: not a cent more for the way a power is worked out
    [InlineData(100000, 600, 12, 0, 100000)]      // no repayments left: all of it is due
    [InlineData(0, 600, 12, 360, 0)]
    [InlineData(-500, 600, 12, 360, 0)]
    [InlineData(50000000, 1000000, 52, 1560, 96153847)]   // a rate whose power would overflow: interest alone, 50000000 × 100 ÷ 52
    public void Repayment_copes_with_odd_loans(long owed, int rateBp, int perYear, int left, long expected) =>
        Assert.Equal(expected, Rates.Repayment(owed, rateBp, perYear, left));

    [Theory]
    [InlineData(50000000L * 600 * 31, 254795)]
    [InlineData(46000000L * 600 * 31, 234411)]
    [InlineData(2000000L * 475 * 30, 7808)]
    [InlineData(300000L * 2099 * 30, 5176)]
    [InlineData(1825000, 1)]
    [InlineData(1824999, 0)]
    [InlineData(-1825000, -1)]
    [InlineData(-1824999, 0)]
    public void Interest_rounds_half_away_from_zero(long units, long expected) => Assert.Equal(expected, Rates.Interest(units));

    [Fact]
    public void A_day_accrues_the_balance_times_the_rate() => Assert.Equal(30_000_000_000, Rates.Accrue(50000000, 600));

    [Theory]
    [InlineData(94800000, 300, 97683433)]
    [InlineData(3100000, -1500, 2665673)]
    public void Twelve_months_of_growth(long cents, int rateBp, long expected)
    {
        for (var month = 0; month < 12; month++) cents += Rates.GrowMonth(cents, rateBp);
        Assert.Equal(expected, cents);
    }

    [Theory]
    [InlineData(8900, 250, 9123)]
    [InlineData(345077, 300, 355429)]
    public void Index_adds_a_year(long cents, int rateBp, long expected) => Assert.Equal(expected, Rates.Index(cents, rateBp));

    [Theory]
    [InlineData(5, 1, 2, 3)]
    [InlineData(-5, 1, 2, -3)]
    [InlineData(4, 1, 3, 1)]
    [InlineData(long.MaxValue, 10000, 10000, long.MaxValue)]
    public void Portion_rounds_half_away_from_zero(long cents, long numerator, long denominator, long expected) =>
        Assert.Equal(expected, Rates.Portion(cents, numerator, denominator));

    /// <summary>Small products are divided in 64 bits and large ones in 128. Both must come to what whole numbers of any size do.</summary>
    [Fact]
    public void Portion_and_shares_are_exact_on_both_sides_of_64_bits()
    {
        var random = new Random(20261226);
        long[] edges = [0, 1, -1, 5_000, -5_000, 922_337_203_685_477, -922_337_203_685_477, 922_337_203_685_478, -922_337_203_685_478, long.MaxValue / 10_000, long.MaxValue, long.MinValue + 1];
        IEnumerable<long> cents = [.. edges, .. Enumerable.Range(0, 5_000).Select(i => random.NextInt64(long.MinValue + 1, long.MaxValue) >> (i % 63))];
        foreach (var amount in cents)
        {
            foreach (var (numerator, denominator) in new[] { (1L, 2L), (3_333L, 10_000L), (9_999L, 10_000L), (1L, Rates.UnitsPerCent), (-250L, 10_000L), (7L, 365L), (10_000L, 10_001L) })
            {
                var product = (System.Numerics.BigInteger)amount * numerator;
                var expected = (System.Numerics.BigInteger.Abs(product) * 2 + denominator) / (2 * denominator) * product.Sign;
                Assert.Equal((long)expected, Rates.Portion(amount, numerator, denominator));
            }

            // 33.34% for Ann, who also gets the cents left over, and 33.33% each for two others.
            var other = (long)((System.Numerics.BigInteger)amount * 3_333 / 10_000);
            var parts = Shares.Split(amount, [new(Sample.Ann, 3_334, 1), new(Sample.Ben, 3_333, 2), new(Sample.Other, 3_333, 3)]);
            Assert.Equal((amount - other - other, other, other), (parts[Sample.Ann], parts[Sample.Ben], parts[Sample.Other]));
        }
    }

    [Fact]
    public void Engine_references_nothing_outside_System() =>
        Assert.All(typeof(Rates).Assembly.GetReferencedAssemblies(), name => Assert.StartsWith("System.", name.Name));
}
