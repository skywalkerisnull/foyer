using Potager.Contracts.Garden.V1;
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
    [InlineData(8, 2, Advice.Now, "Until 28 February")]
    [InlineData(8, 1, Advice.Now, "Until 31 January")]
    [InlineData(9, 12, Advice.Now, "Last weeks: until 31 December")]
    [InlineData(1, 12, Advice.Now, "All year")]
    [InlineData(2, 3, Advice.Soon, "From 1 February")]
    [InlineData(3, 5, Advice.Wait, "From 1 March")]
    [InlineData(null, null, Advice.Unspecified, "")]
    public void When_to_sow_it_is_now_soon_or_wait(int? from, int? to, Advice advice, string says) =>
        Assert.Equal((advice, says), PlantingAdvice.For(new(SowingWindow.Of(from, to), Frost.Unspecified, Start.Direct), PlantingWeather.None, Today, 42) is { } a ? (a.Advice, a.Why) : (Advice.Unspecified, ""));

    [Fact]
    public void Whats_wanted_and_not_in_the_box_is_to_buy()
    {
        Assert.Equal("None in the seed box.", SeedRules.ToBuy(Advice.Now, []));
        Assert.Equal("What's here is probably too old.", SeedRules.ToBuy(Advice.NowUnderCover, [Freshness.Old]));
        Assert.Null(SeedRules.ToBuy(Advice.Now, [Freshness.Old, Freshness.Unknown]));
        Assert.Null(SeedRules.ToBuy(Advice.Wait, []));
        Assert.Null(SeedRules.ToBuy(Advice.Unspecified, []));
        Assert.NotNull(SeedRules.ToBuy(Advice.Soon, []));
    }

    [Fact]
    public void A_packets_days_overrule_the_plants()
    {
        Assert.Equal(55, SeedRules.DaysToHarvest(55, 60));
        Assert.Equal(60, SeedRules.DaysToHarvest(null, 60));
        Assert.Null(SeedRules.DaysToHarvest(null, null));
    }
}
