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
        var likely = new Likely([400, 1_300, 1_300, 2_600]);

        // Halfway between 4 and 13 weeks, and four weeks past the last.
        Assert.Equal([0, 100, 400, 843, 1_300, 1_300, 2_600, 2_800], new[] { 0, 7, 28, 59, 91, 150, 364, 392 }.Select(likely.Half));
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
}
