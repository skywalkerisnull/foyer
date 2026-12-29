using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>Between which amounts the money at hand is likely to be: about eight times in ten.</summary>
public class LikelyTests
{
    private static HouseholdSignals Find(YearsAhead house) => SignalFinder.Find(house.Flows, house.Records);

    /// <summary>A few of the households that it was measured with (the design, section 5), and what really came to them. There it was 75 to 92 in a hundred.</summary>
    [Theory]
    [InlineData("steady", false)]
    [InlineData("noisy", true)]
    [InlineData("a holiday in another month each year", true)]
    public void It_holds_about_eight_times_in_ten(string kind, bool moves)
    {
        var all = Enumerable.Range(2_000, 60).SelectMany(seed =>
        {
            var house = new YearsAhead(kind, 104, seed, isPayPlanned: true, moves: moves);
            var found = Find(house);
            return Likely.Ahead.Select(weeks => Math.Abs(house.Came(weeks) - found.Flows.Sum(f => f.Flow.AtHand * f.For(weeks))) <= found.Likely!.Half(7 * weeks));
        }).ToList();

        Assert.InRange(100 * all.Count(isWithin => isWithin) / all.Count, 72, 95);
    }

    /// <summary>A year and a half, of the shortest there are: one that began lately would make it too narrow. Who has too little is told so, which isn't the same as having nothing.</summary>
    [Fact]
    public void It_comes_after_a_year_and_a_half()
    {
        Assert.Null(Find(new("steady", 77, 1)).Likely!.Halves);
        var house = new YearsAhead("steady", 78, 1);
        Assert.Equal(4, Find(house).Likely!.Halves!.Count);
        Assert.Null(SignalFinder.Find([house.Flows[0] with { Since = house.Today.AddDays(-200) }, .. house.Flows.Skip(1)], house.Records).Likely!.Halves);

        Assert.Null(SignalFinder.Find([], []).Likely);
        Assert.Null(SignalFinder.Find(house.Flows, house.Records, isOn: false).Likely);
    }

    [Fact]
    public void It_starts_at_nothing_and_never_gets_narrower()
    {
        var likely = new Likely([400, 1_300, 1_300, 2_600], []);

        // A quarter of four weeks is half their width, by the root of the time. Halfway between 4 and 13 weeks, and four weeks past the last.
        Assert.Equal([0, 200, 400, 843, 1_300, 1_300, 2_600, 2_800], new[] { 0, 7, 28, 59, 91, 150, 364, 392 }.Select(likely.Half));
        Assert.All(Enumerable.Range(0, 40).Select(seed => Find(new("noisy", 90, seed)).Likely!), l => Assert.Equal(l.Halves!.Order(), l.Halves!));
    }

    /// <summary>$100 each week whatever happens: nothing was ever missed.</summary>
    [Fact]
    public void What_never_strays_has_no_width()
    {
        var today = InventedHouseholds.Today;
        var paid = Enumerable.Range(1, 104).Select(w => new Payment(Guid.NewGuid(), Guid.Empty, today.AddDays(-7 * w), -100_00, "Any Shop")).ToList();

        Assert.Equal([0, 0, 0, 0], SignalFinder.Find([new("food", true, paid, new(today.AddDays(-91), today.AddDays(-1)), today.AddDays(-7 * 104))], []).Likely!.Halves!);
    }

    /// <summary>What moves between two accounts that are both at hand changes nothing, however uneven it is. What goes to shares does.</summary>
    [Fact]
    public void Only_what_leaves_the_money_at_hand_widens_it()
    {
        var house = new YearsAhead("steady", 104, 3, isPayPlanned: true);
        var moved = new YearsAhead("steady", 104, 3, isPayPlanned: true, moves: true).Flows.Where(f => f.IsTransfer).ToList();
        IReadOnlyList<long> With(int atHand) => SignalFinder.Find([.. house.Flows, .. moved.Select(f => f with { AtHand = atHand })], house.Records).Likely!.Halves!;

        Assert.Equal(Find(house).Likely!.Halves, With(0));
        Assert.All(With(-1).Zip(With(0)), w => Assert.True(w.First > w.Second));
    }

    /// <summary>Envelopes have their own amounts, so what they pay for is in no average, and it strays all the same.</summary>
    [Fact]
    public void What_envelopes_pay_for_counts_for_the_range_and_for_nothing_else()
    {
        var house = new YearsAhead("noisy", 104, 4, isPayPlanned: true);
        var (envelope, rest) = (house.Flows.Where(f => f.Name == "things").ToList(), house.Flows.Where(f => f.Name != "things").ToList());

        var (without, with) = (SignalFinder.Find(rest, house.Records), SignalFinder.Find(rest, house.Records, planned: envelope));

        Assert.Equal(without.Flows.Select(f => f.Goes.Cents), with.Flows.Select(f => f.Goes.Cents));
        Assert.Equal((without.Used, without.Plain, without.Stands), (with.Used, with.Plain, with.Stands));
        Assert.All(with.Likely!.Halves!.Zip(without.Likely!.Halves!), w => Assert.True(w.First > w.Second));
    }

    [Fact]
    public void What_was_said_to_be_a_one_off_does_not_widen_it()
    {
        var house = new YearsAhead("steady", 104, 5, isPayPlanned: true);
        var roof = new Payment(Guid.NewGuid(), Guid.Empty, house.Today.AddDays(-150), -20_000_00, "Any Roofer");
        List<PaymentFlow> flows = [house.Flows[0] with { Payments = [.. house.Flows[0].Payments, roof] }, .. house.Flows.Skip(1)];

        Assert.True(SignalFinder.Find(flows, [.. house.Records, roof]).Likely!.Half(364) > Find(house).Likely!.Half(364));
        Assert.Equal(Find(house).Likely!.Halves, SignalFinder.Find(flows, [.. house.Records, roof], answers: new Dictionary<Guid, PaymentSaid> { [roof.Id] = PaymentSaid.OneOff }).Likely!.Halves);
    }

    [Fact]
    public void Amounts_nobody_has_still_fit()
    {
        var today = InventedHouseholds.Today;
        var random = new Random(1);
        var paid = Enumerable.Range(1, 104).Select(w => new Payment(Guid.NewGuid(), Guid.Empty, today.AddDays(-7 * w), -random.NextInt64(1_000_000_000_000_000), "Any Shop")).ToList();

        Assert.True(SignalFinder.Find([new("food", true, paid, new(today.AddDays(-91), today.AddDays(-1)), today.AddDays(-7 * 104))], []).Likely!.Half(364) > 0);
    }

    /// <summary>The same household with a file that ends some weeks ago, and what really came since then.</summary>
    private static (HouseholdSignals Found, Func<int, long> Came) Ended(YearsAhead house, int weeksAgo)
    {
        var end = house.Today.AddDays(-7 * weeksAgo);
        List<PaymentFlow> flows = [.. house.Flows.Select(f => f with { Payments = [.. f.Payments.Where(p => p.On < end)], Weeks = new(f.Weeks.From.AddDays(-7 * weeksAgo), end.AddDays(-1)) })];
        var since = house.Flows.Sum(f => f.AtHand * f.Payments.Where(p => p.On >= end).Sum(p => p.Cents));
        return (SignalFinder.Find(flows, [.. house.Records.Where(p => p.On < end)]), weeks => since + house.Came(weeks));
    }

    /// <summary>
    /// What was spent since the file is filled in with the averages, and is as unknown as what is still to come: the width counts from the end of the records. From today it held 3 in a hundred at a
    /// month when nothing was filled in.
    /// </summary>
    [Theory]
    [InlineData("steady", 2)]
    [InlineData("steady", 4)]
    [InlineData("noisy", 8)]
    public void With_an_old_file_it_holds_as_often(string kind, int ago)
    {
        var all = Enumerable.Range(3_000, 60).SelectMany(seed =>
        {
            var (found, came) = Ended(new(kind, 104 + ago, seed, isPayPlanned: true), ago);
            return Likely.Ahead.Select(weeks => Math.Abs(came(weeks) - found.Flows.Sum(f => f.Flow.AtHand * f.For(ago + weeks))) <= found.Likely!.Half(7 * (ago + weeks)));
        }).ToList();

        Assert.InRange(100 * all.Count(isWithin => isWithin) / all.Count, 72, 95);
    }

    /// <summary>For the design's table: PROSPERA_LIKELY names the file it writes.</summary>
    [Fact]
    public void How_often_it_holds_with_an_old_file()
    {
        if (Environment.GetEnvironmentVariable("PROSPERA_LIKELY") is not { Length: > 0 } file) return;
        var lines = new List<string>();
        foreach (var kind in new[] { "steady", "noisy", "one-offs", "spending rose last year", "December twice as dear" })
        {
            foreach (var ago in new[] { 0, 2, 4, 8 })
            {
                var each = Enumerable.Range(4_000, 480).AsParallel().Select(seed =>
                {
                    var (found, came) = Ended(new(kind, 104 + ago, seed, isPayPlanned: true), ago);
                    long Said(int weeks) => found.Flows.Sum(f => f.Flow.AtHand * f.For(weeks));
                    return Likely.Ahead.Select(weeks => (New: Math.Abs(came(weeks) - Said(ago + weeks)) <= found.Likely!.Half(7 * (ago + weeks)), FromToday: Math.Abs(came(weeks) - Said(ago + weeks)) <= found.Likely!.Half(7 * weeks),
                        NotFilled: Math.Abs(came(weeks) - Said(weeks)) <= found.Likely!.Half(7 * weeks))).ToList();
                }).ToList();
                string Of(Func<(bool New, bool FromToday, bool NotFilled), bool> which) => string.Join(' ', Likely.Ahead.Index().Select(a => 100 * each.Count(e => which(e[a.Index])) / each.Count));
                lines.Add($"{kind}, {ago} weeks: new {Of(e => e.New)}; filled in, from today {Of(e => e.FromToday)}; as it was {Of(e => e.NotFilled)}");
            }
        }

        File.WriteAllLines(file, lines);
    }

    /// <summary>A child's account from ten weeks ago with $15 a week changes nothing. One that much goes through is waited for, and it says which.</summary>
    [Fact]
    public void Short_records_of_little_money_do_not_decide()
    {
        var house = new YearsAhead("steady", 104, 6, isPayPlanned: true);
        var lately = house.Today.AddDays(-70);
        PaymentFlow Lately(long cents) => new("theirs", true, [.. Enumerable.Range(1, 10).Select(w => new Payment(Guid.NewGuid(), Guid.Empty, house.Today.AddDays(-7 * w), -cents, "Any Shop"))], new(lately, house.Today.AddDays(-1)), lately);

        var little = SignalFinder.Find([.. house.Flows, Lately(15_00)], house.Records).Likely!;
        Assert.Equal(4, little.Halves!.Count);
        var much = SignalFinder.Find([.. house.Flows, Lately(400_00)], house.Records).Likely!;
        Assert.Null(much.Halves);
        Assert.Equal([lately], much.Short);
        // When all are short nobody is named.
        Assert.Empty(Find(new("steady", 77, 1)).Likely!.Short);
    }

    [Fact]
    public void A_tenth_of_the_money_or_less_does_not_decide()
    {
        var (first, second) = (new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 20));
        Assert.Equal(second, Likely.First([(first, 10), (second, 90)]));
        Assert.Equal(first, Likely.First([(first, 11), (second, 89)]));
        Assert.Equal(first, Likely.First([(first, 0), (second, 0)]));
    }

    /// <summary>
    /// A fresh account with $80 a week and a card with $20, whose file ends some weeks before. The card has a fifth of the money by its own last 13 weeks, and with 3 of 13 it would have looked like 5%. With
    /// four full weeks or more it decides, and with fewer nothing says what it goes on with. After 13 weeks it is taken to be used no more.
    /// </summary>
    [Theory]
    [InlineData(4, 4, false)]
    [InlineData(9, 9, false)]
    [InlineData(10, 10, true)]
    [InlineData(12, 12, true)]
    [InlineData(14, 0, false)]
    public void An_old_card_beside_a_fresh_account_decides(int weeksOld, int counted, bool isThin)
    {
        var (card, end) = (new Guid(1, 0, 0, new byte[8]), Start.AddDays((-7 * weeksOld) - 1));

        var (on, thin) = Likely.Through(Likely.Shares([(Before, [.. EachWeek(Guid.Empty, 80_00, 0), .. EachWeek(card, 20_00, weeksOld)])], _ => true, new Dictionary<Guid, DateOnly> { [card] = end }, _ => end, Start))!.Value;

        Assert.Equal(Start.AddDays((-7 * counted) - 1), on);
        Assert.Equal(isThin ? [card] : [], thin);
    }

    /// <summary>Four cards of 8% each decide together, and one alone doesn't.</summary>
    [Fact]
    public void Several_small_old_cards_decide_together()
    {
        List<Guid> cards = [.. Enumerable.Range(1, 4).Select(i => new Guid(i, 0, 0, new byte[8]))];
        var end = Start.AddDays((-7 * 10) - 1);
        (DateOnly On, IReadOnlyList<Guid> Thin) With(int old) => Likely.Through(Likely.Shares([(Before, [.. EachWeek(Guid.Empty, 68_00, 0), .. cards.Index().SelectMany(c => EachWeek(c.Item, 8_00, c.Index < old ? 10 : 0))])], _ => true, cards.Take(old).ToDictionary(c => c, _ => end), _ => end, Start))!.Value;

        Assert.Equal(Start.AddDays(-1), With(1).On);
        Assert.Empty(With(1).Thin);
        Assert.Equal(end, With(4).On);
        Assert.Equal(cards, With(4).Thin);
        Assert.Null(Likely.Through(Likely.Shares([(Before, [])], _ => true, new Dictionary<Guid, DateOnly>(), _ => end, Start)));
    }

    /// <summary>$71.43 usually went in the days that a file from this week lacks: the line stays, and only the low side is lower. When more came in it is the high one.</summary>
    [Fact]
    public void What_is_not_filled_in_yet_moves_one_side()
    {
        var range = new PlanBuilder.LikelyRange(new([400, 1_300, 1_300, 2_600], []), Start, default, []);

        Assert.Equal((9_600L, 10_400L), range.On(Start.AddDays(28), 10_000));
        Assert.Equal((2_457L, 10_400L), (range with { NotYetCents = -7_143 }).On(Start.AddDays(28), 10_000));
        Assert.Equal((9_600L, 17_543L), (range with { NotYetCents = 7_143 }).On(Start.AddDays(28), 10_000));
        Assert.Null((range with { Range = null }).On(Start, 10_000));
    }

    /// <summary>
    /// $80 a week on a fresh account and two cards of $10 and $6, whose files end 14 weeks before: 16 of 96 is more than a tenth, and the bigger is first. The smaller alone is 6 of 96. One that was replaced counts with
    /// one that isn't used any more. A year after the last payment nobody asks, and what went through it then counts for nothing.
    /// </summary>
    [Fact]
    public void Accounts_that_seem_out_of_use_are_a_condition_for_a_year()
    {
        var (big, small) = (new Guid(1, 0, 0, new byte[8]), new Guid(2, 0, 0, new byte[8]));

        Assert.Equal([big, small], If(14, 14));
        Assert.Equal([big], If(14, 0));
        Assert.Empty(If(0, 14));
        Assert.Empty(If(8, 8));
        Assert.Equal([big, small], If(8, 14, big));
        Assert.Equal([big], If(52, 0));
        Assert.Empty(If(53, 0));
        // 6 of 86.
        Assert.Empty(If(53, 14));

        IReadOnlyList<Guid> If(int bigs, int smalls, params Guid[] replaced)
        {
            var ends = new[] { (big, bigs), (small, smalls) }.Where(a => a.Item2 > 0).ToDictionary(a => a.Item1, a => Start.AddDays((-7 * a.Item2) - 1));
            return Likely.OutOfUse(Likely.Shares([(Before, [.. EachWeek(Guid.Empty, 80_00, 0), .. EachWeek(big, 10_00, bigs), .. EachWeek(small, 6_00, smalls)])], _ => true, ends, a => ends[a], Start), replaced.ToHashSet(), a => ends[a], Start);
        }
    }

    /// <summary>
    /// The payments of an account that was closed are among the others still. It is in none of what is looked up afterwards: not as the one that decides, nor as one that seems out of use, nor as one that needs a newer file,
    /// though the day its balance is known to is the same as a fresh one's.
    /// </summary>
    [Theory]
    [InlineData(10)]
    [InlineData(15)]
    public void A_closed_account_is_asked_nothing(int weeksOld)
    {
        var (card, end) = (new Guid(1, 0, 0, new byte[8]), Start.AddDays((-7 * weeksOld) - 1));
        IReadOnlyList<Payment> paid = [.. EachWeek(Guid.Empty, 80_00, 0), .. EachWeek(card, 20_00, weeksOld)];

        // While it is open it is asked about, one way or the other.
        var open = Likely.Shares([(Before, paid)], _ => true, new Dictionary<Guid, DateOnly> { [card] = end }, _ => end, Start);
        Assert.Equal([card], weeksOld == 10 ? Likely.Through(open)!.Value.Thin : Likely.OutOfUse(open, new HashSet<Guid>(), _ => end, Start));

        // Nobody has records of a closed one, so nothing says that it is old.
        var closed = Likely.Shares([(Before, paid)], a => a != card, new Dictionary<Guid, DateOnly>(), _ => throw new InvalidOperationException("Only an old account is looked up."), Start);
        Assert.Equal([Guid.Empty], closed.Select(a => a.Account));
        Assert.Equal(Start.AddDays(-1), Likely.Through(closed)!.Value.On);
        Assert.Empty(Likely.Through(closed)!.Value.Thin);
        Assert.Empty(Likely.OutOfUse(closed, new HashSet<Guid>(), _ => null, Start));
        // Nor of one that has lost all its payments.
        Assert.Empty(Likely.OutOfUse(open, new HashSet<Guid> { card }, _ => null, Start));
    }

    /// <summary>
    /// The card's payments end ten weeks before, and its balance was typed in yesterday. The fresh account is known to the same day and needs no newer file. A card with 5% decides nothing, even then.
    /// </summary>
    [Fact]
    public void Only_the_account_with_too_few_weeks_is_named()
    {
        var card = new Guid(1, 0, 0, new byte[8]);

        Assert.Equal([card], With(80_00, 20_00));
        Assert.Empty(With(95_00, 5_00));

        IReadOnlyList<Guid> With(long fresh, long old) => Likely.Through(Likely.Shares([(Before, [.. EachWeek(Guid.Empty, fresh, 0), .. EachWeek(card, old, 10)])], _ => true,
            new Dictionary<Guid, DateOnly> { [card] = Start.AddDays(-71) }, _ => Start.AddDays(-1), Start))!.Value.Thin;
    }

    /// <summary>A Monday, and the 13 weeks before it.</summary>
    private static readonly DateOnly Start = new(2026, 12, 28);
    private static readonly Weeks Before = new(Start.AddDays(-91), Start.AddDays(-1));

    /// <summary>Two years of one payment on each Sunday, up to some weeks ago.</summary>
    private static IEnumerable<Payment> EachWeek(Guid account, long cents, int weeksOld) => Enumerable.Range(weeksOld, 104).Select(w => new Payment(Guid.NewGuid(), account, Start.AddDays((-7 * w) - 1), -cents, "Any Shop"));
}
