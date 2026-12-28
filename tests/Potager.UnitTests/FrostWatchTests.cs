using Potager.Contracts.Garden.V1;
using Potager.Notifications;
using Potager.Rules;
using Potager.Web;

namespace Potager.UnitTests;

public class FrostWatchTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly DateOnly Night = new(2026, 7, 1);
    private static readonly Guid Bed = Guid.NewGuid(), Pot = Guid.NewGuid();

    private static HomeWeather Weather(Func<DateTimeOffset, double?> at, double? min = null) => new("Mallee Hollow", Climate.WarmTemperate, -30, 150, null,
        [.. Enumerable.Range(0, 48).Select(h => new DateTimeOffset(2026, 6, 30, 14, 0, 0, TimeSpan.Zero).AddHours(h)).Select(h => new WeatherHour(h, at(h), null, null, null, null, null, null, null, null, null, null, true, false))],
        [new(Night.AddDays(1), min, null, null, null, null, true, null, null, false)], [], null, null, "", "", "");

    private static InTheCold In(string plant, Frost frost = Frost.Tender, Start start = Start.Seedling, int daysAgo = 90, Guid? bed = null) => new(plant, bed, frost, start, Night.AddDays(-daysAgo));

    [Fact]
    public void Tonight_is_from_this_evening_until_the_morning()
    {
        // Brisbane's 6 pm to 10 am is 8:00 to 24:00 by UTC.
        var dawn = new DateTimeOffset(2026, 7, 1, 20, 0, 0, TimeSpan.Zero);
        Assert.Equal(1, FrostWatch.Coldest(Weather(h => h == dawn ? 1 : 8), Night, Zone));
        // This morning's has been.
        Assert.Equal(8, FrostWatch.Coldest(Weather(h => h == dawn.AddDays(-1) ? 1 : 8), Night, Zone));
        Assert.Equal(-1, FrostWatch.Coldest(Weather(_ => null, min: -1), Night, Zone));
        Assert.Null(FrostWatch.Coldest(Weather(_ => null), Night, Zone));
        Assert.Equal((Night, Night), (FrostWatch.NightOf(GardenClock.At(Night, new(16, 0), Zone), Zone), FrostWatch.NightOf(GardenClock.At(Night.AddDays(1), new(5, 0), Zone), Zone)));
        Assert.Equal(Night.AddDays(1), FrostWatch.NightOf(GardenClock.At(Night.AddDays(1), new(10, 0), Zone), Zone));
    }

    [Fact]
    public void Whats_tender_is_covered_and_young_trays_come_in()
    {
        var frost = FrostWatch.At(Night, 0.8, [In("Tomatoes", bed: Bed), In("Beans", bed: Bed), In("Beans"), In("Broccoli", Frost.Hardy), In("Peas", Frost.Light), In("Lettuce", Frost.Light, Start.Tray, 10, Pot), In("Kale", Frost.Hardy, Start.Tray, 10)], 42)!;
        Assert.Equal("Cover the beans and tomatoes, and bring in the trays of lettuce.", FrostWatch.Detail(frost));
        Assert.Equal([Bed, Pot], frost.Beds);
        Assert.Equal("Frost's likely tonight (about 1°)", FrostWatch.Title(frost, Night));
        Assert.Equal("Frost's likely tomorrow night (about 1°)", FrostWatch.Title(frost, Night.AddDays(-1)));
        Assert.Equal("Frost's likely on Wednesday night (about 1°)", FrostWatch.Title(frost, Night.AddDays(-3)));
        Assert.Equal("Frost's likely this morning (about 1°)", FrostWatch.Title(frost, Night.AddDays(1)));
        Assert.Equal("Cover the aa, bb, cc and 2 others.", FrostWatch.Detail(FrostWatch.At(Night, 1, "ABCDE".Select(c => In($"{c}{char.ToLowerInvariant(c)}")), 42)!));
    }

    [Fact]
    public void A_hard_one_harms_what_takes_a_light_one_and_nothings_said_of_what_nobody_knows()
    {
        InTheCold[] growing = [In("Peas", Frost.Light), In("Mystery", Frost.Unspecified, Start.Tray, 10)];
        Assert.Null(FrostWatch.At(Night, 1, growing, 42));
        Assert.Equal("Cover the peas.", FrostWatch.Detail(FrostWatch.At(Night, -1, growing, 42, hard: true)!));
    }

    [Fact]
    public void Theres_no_news_in_a_garden_with_only_hardy_things_in() => Assert.Null(FrostWatch.At(Night, -5, [In("Broccoli", Frost.Hardy), In("Peas", Frost.Light), In("Strawberries", Frost.Unspecified)], 42));

    [Fact, Setting("potager.tray_weeks")]
    public void Seedlings_leave_their_trays_when_the_home_says()
    {
        var young = In("Tomatoes", start: Start.Tray, daysAgo: 28);
        Assert.Equal("Bring in the trays of tomatoes.", FrostWatch.Detail(FrostWatch.At(Night, 1, [young], 6 * 7)!));
        Assert.Equal("Cover the tomatoes.", FrostWatch.Detail(FrostWatch.At(Night, 1, [young], 4 * 7)!));
    }

    [Fact]
    public void A_weeks_news_is_one_notice()
    {
        DueJob Job(string title, bool last = false) => new(new(JobSort.Sow, Guid.NewGuid()), title, "Until 31 January", last, Night);
        var one = SowNotices.Say([Job("Sow beans")], Night);
        Assert.Equal(("Sow beans", "Until 31 January.", "2026-07-01"), (one.Title, one.Body, one.Occasion));
        var two = SowNotices.Say([Job("Sow beans"), Job("Plant corn", last: true)], Night);
        Assert.Equal(("2 things to sow or plant", "Sow beans. Plant corn, in its last weeks."), (two.Title, two.Body));
        Assert.EndsWith("Sow d, and 2 more.", SowNotices.Say([.. "abcdef".Select(c => Job($"Sow {c}"))], Night).Body, StringComparison.Ordinal);
    }

    [Fact]
    public void The_calendar_has_the_last_day_of_each_run_its_not_in_for()
    {
        DateOnly from = new(2026, 12, 1), to = new(2028, 2, 28);
        PlantNow corn = new() { Plant = new() { Id = "1", Name = "Sweet corn", SowFrom = 11, SowTo = 1 }, Until = "2027-01-31" };
        Assert.Equal([(new(2027, 1, 31), "Last day for sweet corn"), (new(2028, 1, 31), "Last day for sweet corn")], GardenDates.LastDays(corn, from, to).Select(d => (d.Day, d.Title)));
        corn.Started = true;
        Assert.Equal(new DateOnly(2028, 1, 31), Assert.Single(GardenDates.LastDays(corn, from, to)).Day);
        Assert.Empty(GardenDates.LastDays(new() { Plant = new() { SowFrom = 1, SowTo = 12 } }, from, to));
    }
}
