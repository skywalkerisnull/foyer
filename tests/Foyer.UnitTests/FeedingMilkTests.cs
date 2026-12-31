using Feeding.Contracts.V1;
using Feeding.Models;
using Feeding.Module;
using Feeding.Module.Web;
using Feeding.Module.Web.Partials;
using Foyer;
using Foyer.Tests;
using Google.Protobuf.WellKnownTypes;
using Words = Feeding.Module.Web.Words;

namespace Foyer.UnitTests;

/// <summary>Which milks are offered, what another milk is said as, and Today for a child fed with the food.</summary>
public sealed class FeedingMilkTests
{
    private sealed class Only(params string[] off) : IFeatures
    {
        public bool On(string feature) => !off.Contains(feature) && feature != Switches.OtherMilk;
        public bool On(string feature, string subject) => On(feature);
    }

    [Theory]
    [InlineData("", "breast ebm formula")]
    [InlineData(Switches.Breast, "ebm formula")]
    [InlineData(Switches.Breast + " " + Switches.Expressed, "formula")]
    // To stop feeds there's their own switch.
    [InlineData(Switches.Breast + " " + Switches.Expressed + " " + Switches.Formula, "breast ebm")]
    public void With_every_milk_off_breast_and_expressed_are_offered(string off, string offered) =>
        Assert.Equal(offered, string.Join(' ', Milks.Offered(new Used(new Only(off.Split(' ')), 1))));

    [Fact]
    public void Other_milk_is_off_until_someone_chooses_it_and_the_milks_are_listed_together()
    {
        Assert.False(Switches.All.Single(f => f.Id == Switches.OtherMilk).On);
        var at = Switches.All.ToList().FindIndex(f => f.Id == Switches.Breast);
        Assert.Equal(Milks.All.Select(m => m.Switch), Switches.All.Skip(at).Take(4).Select(f => f.Id));
    }

    [Theory]
    [InlineData("2026-03-10", "2027-03-09", true)]
    // Gone on the first birthday.
    [InlineData("2026-03-10", "2027-03-10", false)]
    [InlineData("2024-02-29", "2025-02-27", true)]
    [InlineData(null, "2027-03-09", false)]
    public void Cows_milk_advice_is_said_only_before_the_first_birthday(string? born, string today, bool said) =>
        Assert.Equal(said, Milks.UnderOne(born is null ? null : DateOnly.Parse(born, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void The_switch_has_no_child_to_say_it_of() => Assert.DoesNotContain("12 months", Switches.All.Single(f => f.Id == Switches.OtherMilk).Description, StringComparison.Ordinal);

    [Fact]
    public void Its_said_by_its_food_and_only_with_an_amount_someone_gave()
    {
        var feed = new Feed { OtherMilkFoodId = 7, OtherMilk = "Cow's Milk" };
        Assert.Equal("Cow's Milk", Words.Of(feed));
        feed.OtherMilkMl = 120;
        Assert.Equal("Cow's Milk 120 mL", Words.Of(feed));
        Assert.Equal("Breast", Words.Of(new Feed { Breast = true }));
    }

    [Fact]
    public async Task With_food_Today_says_when_they_were_last_fed_and_offers_no_feed_button()
    {
        var settings = new Chosen().With(FeedingSettings.FeedsLogged, Ways.WithFood);
        var fed = new GetTodayResponse { LastFeed = new Feed { Id = 1, Formula = true, Time = Timestamp.FromDateTime(new(2026, 7, 3, 1, 0, 0, DateTimeKind.Utc)) }, Feeds = 1, UnmeasuredFeeds = 1 };
        var page = await FeedingLookTests.DrawAsync<TodayBody>("/feeding/today", [], today: fed, settings: settings);
        Assert.Contains("Last fed", page, StringComparison.Ordinal);
        Assert.Contains("Food and milk", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/feeding/log/feed", page, StringComparison.Ordinal);
        Assert.Contains("1 with no amount", page, StringComparison.Ordinal);
        Assert.Contains("/feeding/log/feed", await FeedingLookTests.DrawAsync<TodayBody>("/feeding/today", [], today: fed), StringComparison.Ordinal);
    }
}
