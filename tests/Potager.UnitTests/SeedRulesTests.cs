using System.Globalization;
using Potager.Rules;

namespace Potager.UnitTests;

public class SeedRulesTests
{
    private static readonly DateOnly Today = D("2026-12-28");

    private static DateOnly D(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public void A_use_by_on_the_packet_beats_the_plants_years()
    {
        Assert.Equal(D("2027-06-30"), SeedRules.GoodUntil(D("2027-06-30"), D("2020-01-01"), 3));
        Assert.Equal(D("2029-02-28"), SeedRules.GoodUntil(null, D("2028-02-29"), 1));
    }

    [Fact]
    public void Seed_with_no_dates_is_never_called_old()
    {
        Assert.Equal(Freshness.Unknown, SeedRules.Age(SeedRules.GoodUntil(null, null, 3), Today));
        // A date, for a plant whose seed nobody has said keeps for how long.
        Assert.Equal(Freshness.Unknown, SeedRules.Age(SeedRules.GoodUntil(null, D("2001-01-01"), null), Today));
    }

    [Theory]
    [InlineData("2026-12-27", Freshness.Old)]
    [InlineData("2026-12-28", Freshness.UseThisSeason)]
    [InlineData("2027-12-27", Freshness.UseThisSeason)]
    [InlineData("2027-12-28", Freshness.Good)]
    public void The_last_year_is_use_this_season(string until, Freshness age) => Assert.Equal(age, SeedRules.Age(D(until), Today));

    [Theory]
    [InlineData(8, 2, Timing.Now, "Until 28 February")]
    [InlineData(8, 1, Timing.Now, "Until 31 January")]
    [InlineData(9, 12, Timing.Now, "Last weeks: until 31 December")]
    [InlineData(1, 12, Timing.Now, "All year")]
    [InlineData(2, 3, Timing.Soon, "From 1 February")]
    [InlineData(3, 5, Timing.Wait, "From 1 March")]
    [InlineData(null, null, Timing.Unknown, "")]
    public void When_to_sow_it_is_now_soon_or_wait(int? from, int? to, Timing timing, string says) => Assert.Equal((timing, says), SeedRules.When(SowingWindow.Of(from, to), Today));

    [Fact]
    public void Whats_wanted_and_not_in_the_box_is_to_buy()
    {
        var (open, shut) = (SowingWindow.Of(8, 2), SowingWindow.Of(4, 7));
        Assert.Equal("None in the seed box.", SeedRules.ToBuy(open, [], Today));
        Assert.Equal("What's here is probably too old.", SeedRules.ToBuy(open, [Freshness.Old], Today));
        Assert.Null(SeedRules.ToBuy(open, [Freshness.Old, Freshness.Unknown], Today));
        Assert.Null(SeedRules.ToBuy(shut, [], Today));
        Assert.Null(SeedRules.ToBuy(null, [], Today));
        Assert.NotNull(SeedRules.ToBuy(shut, [], D("2027-02-18")));
        Assert.Null(SeedRules.ToBuy(shut, [], D("2027-02-17")));
    }

    [Fact]
    public void A_packets_days_overrule_the_plants()
    {
        Assert.Equal(55, SeedRules.DaysToHarvest(55, 60));
        Assert.Equal(60, SeedRules.DaysToHarvest(null, 60));
        Assert.Null(SeedRules.DaysToHarvest(null, null));
    }
}
