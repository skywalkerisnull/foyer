using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Holdings;

namespace Prospera.UnitTests;

/// <summary>What entries add up to, against figures worked out by hand in each test.</summary>
public sealed class HoldingTests
{
    private const long U = Whole.Unit;
    private static readonly Guid Account = Guid.CreateVersion7(), Other = Guid.CreateVersion7();
    private static readonly DateOnly Start = new(2026, 1, 1);
    private readonly List<HoldingEntryEntity> entries = [];
    private readonly List<SecuritySplitEntity> splits = [];
    private readonly List<SecurityPriceEntity> prices = [];

    /// <summary>So many days after the start.</summary>
    private static DateOnly Day(int days) => Start.AddDays(days);

    private void Add(int day, HoldingEntryKind kind, long unitsE8, long cents, long brokerage = 0, CostBasis basis = CostBasis.Exact, Guid? to = null, Guid? account = null) => entries.Add(new()
    {
        Id = Guid.CreateVersion7(), AccountId = account ?? Account, Kind = kind, Date = Day(day), UnitsE8 = unitsE8, AmountCents = cents, BrokerageCents = brokerage, CostBasis = basis, OtherAccountId = to,
    });

    private void Price(int day, long micros) => prices.Add(new() { Date = Day(day), PriceMicros = micros, Source = PriceSource.Typed });

    private SecurityBook Book() => new(entries, splits, prices);

    private static HoldingReturn All(SecurityBook book, int day, Guid? account = null) => HoldingReturn.Of(book, book.Lines[account ?? Account], null, Day(day));

    /// <summary>That the gain is the gain on what is held, on what was sold, and dividends, to the cent.</summary>
    private static void AssertAddsUp(SecurityBook book, int day, Guid? account = null)
    {
        var line = book.Lines[account ?? Account];
        var level = line.On(Day(day))!;
        var dividends = line.Flows.Where(f => f.Kind is FlowKind.PaidOut or FlowKind.Reinvested).Sum(f => f.Cents!.Value);
        Assert.Equal(All(book, day, account).GainCents, book.WorthOn(line, Day(day)) - level.CostCents + level.SoldGainCents + dividends);
    }

    [Theory]
    // The design's: 120.5 units at $98.765 is $11,901.1825.
    [InlineData(12_050_000_000, 98_765_000, 11_901_18)]
    // Half a cent goes away from zero: 1 unit at $0.005, and 3 at $0.005 is 1.5 cents.
    [InlineData(U, 5_000, 1)]
    [InlineData(3 * U, 5_000, 2)]
    [InlineData(U, 4_999, 0)]
    // A hundred million units at a million dollars, the most of each, still fits.
    [InlineData(Whole.MostUnits, Whole.MostPrice, 10_000_000_000_000_000)]
    public void Worth_is_units_times_the_price_rounded_once(long units, long price, long cents) => Assert.Equal(cents, Whole.Worth(units, price));

    [Fact]
    public void Halves_go_away_from_zero_either_way_and_too_much_is_refused()
    {
        Assert.Equal((3, -3, 2, -2), (Whole.Divide(5, 2), Whole.Divide(-5, 2), Whole.Divide(7, 3) , Whole.Divide(-7, 3)));
        Assert.Equal(1, Whole.Divide(1, 2));
        Assert.Throws<OverflowException>(() => Whole.Divide(Int128.MaxValue, 1));
    }

    [Fact]
    public void A_buy_part_way_through_counts_for_the_part_it_was_there()
    {
        // 100 at $10 with a year of 200 days, then 50 at $12 half way. At $13 the 150 are worth $1,950.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Add(100, HoldingEntryKind.Buy, 50 * U, 600_00);
        Price(200, 13_000_000);
        var all = All(Book(), 200);

        // 1,950 - 1,600 = 350. At work: 1,000 + 600 x 100/200 = 1,300. 350 / 1,300 = 26.923%.
        Assert.Equal((1_950_00, 350_00), (all.EndCents, all.GainCents));
        Assert.Equal(new ReturnRate(26_92, null, 200), ReturnRate.Of([all]));
        AssertAddsUp(Book(), 200);

        // From day 100, when they were 150 at $12: 1,950 - 1,800 = 150, and 150 / 1,800 = 8.333%.
        var since = HoldingReturn.Of(Book(), Book().Lines[Account], Day(100), Day(200));
        Assert.Equal((1_800_00, 0, 150_00), (since.StartCents, since.PutInCents, since.GainCents));
        Assert.Equal(8_33, ReturnRate.Of([since]).Bp);
    }

    [Fact]
    public void Selling_everything_keeps_what_was_made_and_later_days_dont_count()
    {
        // $1,000 with $10 brokerage in it, sold for $1,200 after brokerage, 100 days later. Now is day 500.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00, 10_00);
        Add(100, HoldingEntryKind.Sell, 100 * U, 1_200_00, 10_00);
        var book = Book();
        var all = All(book, 500);

        // 1,200 - 1,000 = 200, and 200 / 1,000 = 20%. Held for 100 days, so there is no yearly rate.
        Assert.Equal((0, 200_00), (all.EndCents, all.GainCents));
        Assert.Equal(new ReturnRate(20_00, null, 100), ReturnRate.Of([all]));
        Assert.Equal((0L, 0L, 200_00L), (book.Lines[Account].On(Day(500))!.UnitsE8, book.Lines[Account].On(Day(500))!.CostCents, book.Lines[Account].On(Day(500))!.SoldGainCents));
        // A price without brokerage: (1,000 - 10) / 100, then (1,200 + 10) / 100.
        Assert.Equal([9_900_000L, 12_100_000L], book.Points.Select(p => p.Micros));
        AssertAddsUp(book, 500);
    }

    [Fact]
    public void Part_of_the_units_takes_its_part_of_the_cost_once_rounded()
    {
        // 3 units for $100.00. One takes 33.33 with it, the next half of 66.67, rounded up, and the last what is left.
        Add(0, HoldingEntryKind.Buy, 3 * U, 100_00);
        foreach (var day in new[] { 1, 2, 3 }) Add(day, HoldingEntryKind.Sell, U, 40_00);
        var book = Book();
        Assert.Equal([100_00L, 66_67L, 33_33L, 0L], book.Lines[Account].Levels.Select(l => l.CostCents!.Value));
        Assert.Equal([0L, 6_67L, 6_66L + 6_67L - 0L, 20_00L], book.Lines[Account].Levels.Select(l => l.SoldGainCents!.Value));
        AssertAddsUp(book, 2);
        AssertAddsUp(book, 3);
    }

    [Fact]
    public void A_dividend_in_cash_is_gain_and_one_reinvested_is_not_more_put_in()
    {
        // 100 at $10. $30 in cash at day 50. $40 reinvested as 4 units at day 100. At $11 the 104 are worth $1,144.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Add(50, HoldingEntryKind.Dividend, 0, 30_00);
        Add(100, HoldingEntryKind.Reinvested, 4 * U, 40_00);
        Price(200, 11_000_000);
        var book = Book();
        var all = All(book, 200);

        // 1,144 - 1,000 + 30 = 174 on 1,000: 17.4%.
        Assert.Equal((1_000_00, 30_00, 174_00), (all.PutInCents, all.PaidOutCents, all.GainCents));
        Assert.Equal(17_40, ReturnRate.Of([all]).Bp);
        // On what is held 1,144 - 1,040 = 104, and dividends 70.
        Assert.Equal(1_040_00, book.Lines[Account].On(Day(200))!.CostCents);
        AssertAddsUp(book, 200);
        // The plan's price isn't a day's close.
        Assert.DoesNotContain(book.Points, p => p.Date == Day(100));
    }

    [Fact]
    public void A_split_changes_units_and_price_but_no_money()
    {
        // 100 at $10, then 2 for 1. The next price, $5.50 a new unit, comes 10 days later.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        splits.Add(new() { Date = Day(50), NewUnits = 2, OldUnits = 1 });
        Price(60, 5_500_000);
        var book = Book();
        var line = book.Lines[Account];

        // Until then the old price is worked into new units: 200 at $5.
        Assert.Equal((200 * U, 1_000_00, 5_000_000), (line.UnitsOn(Day(50)), book.WorthOn(line, Day(50)), book.PriceFor(book.PriceOn(Day(50))!, Day(50))));
        Assert.Equal((100 * U, 1_000_00), (line.UnitsOn(Day(49)), book.WorthOn(line, Day(49))));
        // 200 at $5.50 is $1,100: 10%.
        Assert.Equal((1_100_00, 100_00), (All(book, 60).EndCents, All(book, 60).GainCents));
        Assert.Equal(10_00, ReturnRate.Of([All(book, 60)]).Bp);
        AssertAddsUp(book, 60);
    }

    [Fact]
    public void A_consolidation_rounds_units_and_a_correction_puts_them_right_at_no_cost()
    {
        // 105 units become 10.5, and the registry keeps 11.
        Add(0, HoldingEntryKind.Buy, 105 * U, 1_050_00);
        splits.Add(new() { Date = Day(10), NewUnits = 1, OldUnits = 10 });
        Add(10, HoldingEntryKind.Correction, 11 * U, 0);
        var book = Book();
        Assert.Equal((11 * U, 1_050_00), (book.Lines[Account].UnitsOn(Day(10)), book.Lines[Account].On(Day(10))!.CostCents));
        // At $10 before, so $100 now: 11 x 100 = $1,100.
        Assert.Equal(1_100_00, book.WorthOn(book.Lines[Account], Day(10)));
        AssertAddsUp(book, 10);
    }

    [Fact]
    public void An_unknown_cost_hides_the_gain_since_the_start_but_not_a_later_period()
    {
        // 100 that came on day 0, when they were $10. $12 at day 100, $15 at day 200.
        Add(0, HoldingEntryKind.AlreadyOwn, 100 * U, 0, basis: CostBasis.NotKnown);
        Price(0, 10_000_000);
        Price(100, 12_000_000);
        Price(200, 15_000_000);
        var book = Book();
        Assert.Null(book.Check());
        Assert.Null(All(book, 200).GainCents);
        Assert.Equal(new ReturnRate(null, null, 0), ReturnRate.Of([All(book, 200)]));
        Assert.Null(book.Lines[Account].On(Day(200))!.CostCents);

        // 1,500 - 1,200 = 300: 25%. And from before they came, 1,500 - 1,000 = 500: 50%.
        var (later, before) = (HoldingReturn.Of(book, book.Lines[Account], Day(100), Day(200)), HoldingReturn.Of(book, book.Lines[Account], Day(-30), Day(200)));
        Assert.Equal((300_00, 500_00), (later.GainCents, before.GainCents));
        Assert.Equal((25_00, 50_00), (ReturnRate.Of([later]).Bp, ReturnRate.Of([before]).Bp));
    }

    [Fact]
    public void An_estimated_cost_counts_since_the_start_and_worth_that_day_in_a_period()
    {
        // 100 bought long ago for about $800, and $10 each when counting began. $11 now.
        Add(10, HoldingEntryKind.AlreadyOwn, 100 * U, 800_00, basis: CostBasis.Estimate);
        Price(10, 10_000_000);
        Price(50, 11_000_000);
        var book = Book();
        Assert.Equal(CostBasis.Estimate, book.Lines[Account].On(Day(50))!.Basis);
        // 1,100 - 800 = 300 of 800 is 37.5%. In the period, 1,100 - 1,000 = 100 of 1,000 is 10%.
        Assert.Equal((300_00, 37_50), (All(book, 50).GainCents, ReturnRate.Of([All(book, 50)]).Bp));
        var period = HoldingReturn.Of(book, book.Lines[Account], Day(0), Day(50));
        Assert.Equal((100_00, 10_00), (period.GainCents, ReturnRate.Of([period]).Bp));
        AssertAddsUp(book, 50);
    }

    [Fact]
    public void Days_with_nothing_invested_count_for_nothing()
    {
        // $1,000 for 100 days, sold for $1,200. Nothing for 200. $1,000 again on day 300, worth $1,050 on day 400.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Add(100, HoldingEntryKind.Sell, 100 * U, 1_200_00);
        Add(300, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Price(400, 10_500_000);
        var book = Book();
        var all = All(book, 400);

        // 1,050 - 2,000 + 1,200 = 250. 200 days held: 1,000 - 1,200 x 100/200 + 1,000 x 100/200 = 900. 250 / 900 = 27.778%.
        Assert.Equal(250_00, all.GainCents);
        Assert.Equal(new ReturnRate(27_78, null, 200), ReturnRate.Of([all]));
        // What came later has its own cost.
        Assert.Equal(1_000_00, book.Lines[Account].On(Day(400))!.CostCents);
        AssertAddsUp(book, 400);
    }

    [Fact]
    public void Over_more_than_a_year_the_yearly_rate_compounds_to_it()
    {
        // 21% over two years of 365 days is 10% a year. Over 366 days or fewer there is none.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Price(366, 12_100_000);
        var book = Book();
        Assert.Equal(new ReturnRate(21_00, 10_00, 730), ReturnRate.Of([All(book, 730)]));
        Assert.Equal(new ReturnRate(21_00, null, 366), ReturnRate.Of([All(book, 366)]));
        // Losing all of it is -100%, however long it took.
        prices.Clear();
        Price(366, 0);
        Assert.Equal(new ReturnRate(-100_00, -100_00, 730), ReturnRate.Of([All(Book(), 730)]));
    }

    [Fact]
    public void Bought_today_nothing_has_been_made_yet_but_the_brokerage()
    {
        // $1,000 with $10 brokerage: the units are worth $990.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00, 10_00);
        var all = All(Book(), 0);
        Assert.Equal(-10_00, all.GainCents);
        Assert.Equal(new ReturnRate(-1_00, null, 0), ReturnRate.Of([all]));
    }

    [Fact]
    public void Bought_and_sold_on_one_day_the_loss_is_a_part_of_what_was_put_in()
    {
        // $1,000 in and $990 out: -10 of 1,000 is -1%.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Add(0, HoldingEntryKind.Sell, 100 * U, 990_00);
        var all = All(Book(), 0);
        Assert.Equal(-10_00, all.GainCents);
        Assert.Equal(new ReturnRate(-1_00, null, 0), ReturnRate.Of([all]));
    }

    [Fact]
    public void What_units_cost_long_ago_is_no_price_once_there_is_one()
    {
        // 120.5 at $98.765. Then 100 more come that cost $5,000 years ago.
        Add(0, HoldingEntryKind.AlreadyOwn, 12_050_000_000, 10_000_00);
        Price(0, 98_765_000);
        Add(10, HoldingEntryKind.TransferIn, 100 * U, 5_000_00, account: Other);
        Assert.Equal(98_765_000, Book().PriceOn(Day(10))!.Micros);
        Assert.Equal(11_901_18, Book().WorthOn(Book().Lines[Account], Day(10)));
        // 100 x 98.765 = $9,876.50.
        Assert.Equal(9_876_50, Book().WorthOn(Book().Lines[Other], Day(10)));

        // Nor once there has been a trade.
        prices.Clear();
        entries.Clear();
        Add(0, HoldingEntryKind.Buy, 10 * U, 987_65);
        Add(10, HoldingEntryKind.AlreadyOwn, 100 * U, 5_000_00, account: Other);
        Assert.Equal(98_765_000, Book().PriceOn(Day(10))!.Micros);
        // It is all there is until a price: 5,000 / 100 = $50, and a later price doesn't change the days before it.
        entries.RemoveAt(0);
        Price(20, 98_765_000);
        Assert.Equal((50_000_000, 98_765_000), (Book().PriceOn(Day(19))!.Micros, Book().PriceOn(Day(20))!.Micros));
    }

    [Fact]
    public void A_price_is_far_when_more_than_double_or_less_than_half_of_the_last()
    {
        Add(0, HoldingEntryKind.Buy, 10 * U, 1_000_00);
        Add(20, HoldingEntryKind.AlreadyOwn, U, 1_00, account: Other);
        (PricePoint? Last, bool IsFar) Of(int day, long micros) => Book().Compare([(Day(day), micros, false)])[Day(day)];

        // $100 before: exactly double and exactly half are not far.
        Assert.Equal([false, true, false, true], new long[] { 200_000_000, 200_000_001, 50_000_000, 49_999_999 }.Select(p => Of(10, p).IsFar));
        Assert.Equal((Day(0), 100_000_000), (Of(30, 1).Last!.Date, Of(30, 1).Last!.Micros));
        // There is none before the buy to compare with, and what units cost is nothing to go by.
        Assert.Null(Of(-1, 1).Last);
        entries.RemoveAt(0);
        Assert.Null(Of(30, 98_000_000).Last);

        // One it takes the place of doesn't count, and a 2 for 1 split makes $100 into $50.
        Price(0, 100_000_000);
        Price(10, 9_000_000);
        splits.Add(new() { Date = Day(10), NewUnits = 2, OldUnits = 1 });
        Assert.Equal((50_000_000, false), (Of(10, 26_000_000).Last!.Micros, Of(10, 26_000_000).IsFar));

        // A slip in a list isn't what the next is held against, unless it is said to be right.
        prices.RemoveAt(1);
        Assert.Equal([true, false], Book().Compare([(Day(11), 500_000_000, false), (Day(12), 51_000_000, false)]).OrderBy(c => c.Key).Select(c => c.Value.IsFar));
        Assert.Equal([true, true], Book().Compare([(Day(11), 500_000_000, true), (Day(12), 51_000_000, false)]).OrderBy(c => c.Key).Select(c => c.Value.IsFar));
    }

    [Fact]
    public void Units_moved_to_another_account_take_their_cost_and_nothing_is_gained()
    {
        // 100 for $1,000. 40 go on day 100, when a price is $12. At $15 on day 200, 60 are worth $900 and 40 $600.
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Add(100, HoldingEntryKind.TransferOut, 40 * U, 0, to: Other);
        Price(100, 12_000_000);
        Price(200, 15_000_000);
        var book = Book();
        Assert.Equal((600_00, 400_00), (book.Lines[Account].On(Day(200))!.CostCents, book.Lines[Other].On(Day(200))!.CostCents));
        // 900 - 600 = 300 and 600 - 400 = 200: 500 together, as if nothing had moved.
        Assert.Equal((300_00, 200_00), (All(book, 200).GainCents, All(book, 200, Other).GainCents));
        AssertAddsUp(book, 200);
        AssertAddsUp(book, 200, Other);

        // Over days 50 to 200, from 1,000: 900 + 480 - 1,000 = 380 here, and 600 - 480 = 120 there. 500 together again.
        var (here, there) = (HoldingReturn.Of(book, book.Lines[Account], Day(50), Day(200)), HoldingReturn.Of(book, book.Lines[Other], Day(50), Day(200)));
        Assert.Equal((380_00, 120_00), (here.GainCents, there.GainCents));
        // 500 / 1,000: what moved is still at work.
        Assert.Equal(50_00, ReturnRate.Of([here, there]).Bp);
    }

    [Fact]
    public void A_persons_price_is_used_before_a_trades_and_a_later_trade_before_an_older_price()
    {
        Add(0, HoldingEntryKind.Buy, 100 * U, 1_000_00);
        Price(0, 10_500_000);
        Add(30, HoldingEntryKind.Buy, 100 * U, 1_100_00);
        var book = Book();
        Assert.Equal((10_500_000, PriceSource.Typed), (book.PriceOn(Day(29))!.Micros, book.PriceOn(Day(29))!.Source));
        Assert.Equal((11_000_000, PriceSource.Trade), (book.PriceOn(Day(99))!.Micros, book.PriceOn(Day(99))!.Source));
        Assert.Equal(Day(0), book.PriceBefore(Day(99))!.Date);
        Assert.Null(book.PriceOn(Day(-1)));
    }

    [Fact]
    public void What_cant_be_right_is_noted_with_its_day()
    {
        Add(0, HoldingEntryKind.Buy, 10 * U, 100_00);
        Add(5, HoldingEntryKind.Sell, 11 * U, 100_00);
        Assert.Equal((BookProblem.TooFewUnits, Day(5)), Book().Check());

        // Bought and sold the same day is fine, in whichever order it was entered.
        entries.Clear();
        Add(5, HoldingEntryKind.Sell, 11 * U, 100_00);
        Add(5, HoldingEntryKind.Buy, 11 * U, 100_00);
        Assert.Null(Book().Check());

        entries.Clear();
        Add(3, HoldingEntryKind.AlreadyOwn, 10 * U, 0, basis: CostBasis.NotKnown);
        Assert.Equal((BookProblem.NoPrice, Day(3)), Book().Check());
        Price(4, 1_000_000);
        Assert.Equal((BookProblem.NoPrice, Day(3)), Book().Check());
        Price(2, 1_000_000);
        Assert.Null(Book().Check());

        // 100 million units at $2,000 is more than an amount can be.
        entries.Clear();
        Add(3, HoldingEntryKind.AlreadyOwn, Whole.MostUnits, 0, basis: CostBasis.NotKnown);
        Price(9, 2_000_000_000);
        Assert.Equal((BookProblem.TooLarge, Day(9)), Book().Check());
    }
}
