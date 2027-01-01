using System.Globalization;
using Tablinum.Bins;
using Tablinum.Contracts.Bins.V1;
using Tablinum.Web;

namespace Tablinum.UnitTests;

/// <summary>Which bins are collected when, in a made-up town whose truck comes on Wednesdays.</summary>
public class BinRulesTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
    private static readonly Guid Red = new("00000000-0000-0000-0000-000000000001"), Yellow = new("00000000-0000-0000-0000-000000000002");
    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateTimeOffset At(string here) => new(DateTime.ParseExact(here, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), TimeSpan.FromHours(10));
    private static readonly BinTimes Weekly = new BinTimes.Every(1, null, null);

    private static HomeRule Home(HolidayRule rule = HolidayRule.Usual, string never = "", params string[] holidays) => new(DayOfWeek.Wednesday, rule, BinRules.DaysOfYear(never).Days, holidays.Select(D).ToHashSet());
    private static string[] Days(BinTimes times, HomeRule home, string first, string last) => [.. BinRules.Days([new(Red, times)], home, D(first), D(last)).On.Select(c => c.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))];

    [Fact]
    [Setting("tablinum.bins_day")]
    public void A_bin_follows_the_homes_day_unless_it_has_its_own()
    {
        Assert.Equal(["2026-06-03", "2026-06-10"], Days(Weekly, Home(), "2026-06-01", "2026-06-14"));
        Assert.Equal(["2026-06-05", "2026-06-12"], Days(Weekly, Home() with { Usual = DayOfWeek.Friday }, "2026-06-01", "2026-06-14"));
        Assert.Equal(["2026-06-02", "2026-06-09"], Days(new BinTimes.Every(1, null, DayOfWeek.Tuesday), Home(), "2026-06-01", "2026-06-14"));
    }

    [Theory]
    [InlineData("2026-06-03")] // that week
    [InlineData("2026-06-07")] // its Sunday: weeks go from Monday here, whatever a calendar shows
    [InlineData("2026-07-01")] // one still to come
    [InlineData("2025-12-31")] // over a new year
    public void Every_second_week_is_counted_from_any_week_it_was(string known) =>
        Assert.Equal(["2026-06-03", "2026-06-17", "2026-07-01"], Days(new BinTimes.Every(2, D(known), null), Home(), "2026-06-01", "2026-07-07"));

    [Fact]
    public void The_others_go_the_week_after_what_went_last()
    {
        var (on, _) = BinRules.Days([new(Red, new BinTimes.Every(2, D("2026-05-27"), null)), new(Yellow, new BinTimes.Every(2, D("2026-06-03"), null))], Home(), D("2026-06-01"), D("2026-06-28"));
        Assert.Equal([Yellow, Red, Yellow, Red], on.Select(c => c.Bin));
    }

    [Fact]
    public void Chosen_weekdays_and_given_days()
    {
        Assert.Equal(["2026-06-01", "2026-06-04"], Days(new BinTimes.Weekly([DayOfWeek.Monday, DayOfWeek.Thursday]), Home(), "2026-06-01", "2026-06-07"));
        Assert.Equal(["2026-06-06", "2026-08-01"], Days(new BinTimes.On([D("2026-08-01"), D("2026-06-06"), D("2026-09-09")]), Home(), "2026-06-01", "2026-08-31"));
    }

    [Theory]
    [Setting("tablinum.bins_holidays")]
    [InlineData(HolidayRule.Usual, "2026-06-03 2026-06-05", "")]
    [InlineData(HolidayRule.Later, "2026-06-04 2026-06-05", "")]
    [InlineData(HolidayRule.Week, "2026-06-04 2026-06-06", "")]
    [InlineData(HolidayRule.Ask, "2026-06-05", "2026-06-03")]
    public void A_public_holiday_does_what_the_home_chose(HolidayRule rule, string on, string asked)
    {
        var found = BinRules.Days([new(Red, Weekly), new(Yellow, new BinTimes.Every(1, null, DayOfWeek.Friday))], Home(rule, holidays: "2026-06-03"), D("2026-06-01"), D("2026-06-07"));
        Assert.Equal(on, string.Join(' ', found.On.Select(c => c.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        Assert.Equal(asked, string.Join(' ', found.Off.Where(o => o.Asks).Select(o => o.Planned.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
    }

    [Fact]
    public void Two_holidays_together_put_it_off_twice()
    {
        Assert.Equal(["2026-06-05"], Days(Weekly, Home(HolidayRule.Later, holidays: ["2026-06-03", "2026-06-04"]), "2026-06-01", "2026-06-07"));
        Assert.Equal(["2026-06-05"], Days(Weekly, Home(HolidayRule.Week, holidays: ["2026-06-01", "2026-06-04"]), "2026-06-01", "2026-06-07"));
        // The week after is as it always is.
        Assert.Equal(["2026-06-10"], Days(Weekly, Home(HolidayRule.Week, holidays: ["2026-06-01", "2026-06-04"]), "2026-06-08", "2026-06-14"));
        // Put off over the end of what's asked for, it's in the days after.
        Assert.Equal(["2026-06-08"], Days(new BinTimes.Every(1, null, DayOfWeek.Sunday), Home(HolidayRule.Later, holidays: "2026-06-07"), "2026-06-08", "2026-06-13"));
    }

    [Theory]
    [Setting("tablinum.bins_never")]
    [InlineData(HolidayRule.Usual, "", "2026-09-23 no")]
    [InlineData(HolidayRule.Later, "2026-09-24", "")]
    [InlineData(HolidayRule.Ask, "", "2026-09-23 asks")]
    public void A_day_theres_never_a_collection_is_a_holiday_each_year(HolidayRule rule, string on, string off)
    {
        var found = BinRules.Days([new(Red, Weekly)], Home(rule, "23 September"), D("2026-09-21"), D("2026-09-27"));
        Assert.Equal(on, string.Join(' ', found.On.Select(c => c.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        Assert.Equal(off, string.Join(' ', found.Off.Select(c => c.Planned.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (c.Asks ? " asks" : " no"))));
    }

    [Fact]
    public void Days_of_the_year_are_read_as_people_write_them()
    {
        var (days, not) = BinRules.DaysOfYear("25 December, 1 Jan; September 9, 29 February, 3/4, the day after");
        Assert.Equal([(12, 25), (1, 1), (9, 9), (2, 29), (4, 3)], days);
        Assert.Equal(["the day after"], not);
        Assert.Empty(BinRules.DaysOfYear("").Days);
    }

    [Fact]
    public void A_moved_day_moves_that_time_alone_and_beats_the_holiday_rule()
    {
        var moved = new BinPlan(Red, Weekly, Changes: new Dictionary<DateOnly, DateOnly?> { [D("2026-06-03")] = D("2026-06-06"), [D("2026-06-10")] = null });
        var (on, off) = BinRules.Days([moved], Home(HolidayRule.Later, holidays: "2026-06-03"), D("2026-06-01"), D("2026-06-21"));
        Assert.Equal([D("2026-06-06"), D("2026-06-17")], on.Select(c => c.Day));
        Assert.Equal(D("2026-06-03"), on[0].Planned);
        Assert.Equal(new NoCollection(Red, D("2026-06-10"), false, true), Assert.Single(off));
        // Moved onto its next one, it goes once.
        var onto = new BinPlan(Red, Weekly, Changes: new Dictionary<DateOnly, DateOnly?> { [D("2026-06-03")] = D("2026-06-10") });
        Assert.Single(BinRules.Days([onto], Home(), D("2026-06-01"), D("2026-06-14")).On);
    }

    [Fact]
    public void A_pause_leaves_out_its_days_and_no_others()
    {
        var away = new BinPlan(Red, Weekly, D("2026-06-10"), D("2026-06-17"));
        Assert.Equal([D("2026-06-03"), D("2026-06-24")], BinRules.Days([away], Home(), D("2026-06-01"), D("2026-06-28")).On.Select(c => c.Day));
        Assert.Equal([D("2026-06-03")], BinRules.Days([away with { PausedUntil = null }], Home(), D("2026-06-01"), D("2026-06-28")).On.Select(c => c.Day));
    }

    [Fact]
    public void Turns_go_week_about_from_monday()
    {
        Guid[] both = [Red, Yellow];
        Assert.Equal([Red, Red, Yellow, Red, Yellow], new[] { "2026-06-01", "2026-06-07", "2026-06-08", "2026-06-15", "2026-05-31" }.Select(d => BinRules.Turn(both, D("2026-06-03"), D(d))!.Value));
        Assert.Equal(Red, BinRules.Turn([Red], D("2026-06-03"), D("2026-08-08")));
        Assert.Null(BinRules.Turn([], D("2026-06-03"), D("2026-06-03")));
    }

    [Theory]
    [Setting("tablinum.bins_remind_at")]
    [InlineData("18:00", "2026-06-02 17:59", false)]
    [InlineData("18:00", "2026-06-02 18:00", true)]
    [InlineData("20:30", "2026-06-02 18:00", false)]
    [InlineData("18:00", "2026-06-03 06:30", true)]
    [InlineData("18:00", "2026-06-04 00:00", false)] // the truck's day has gone
    public void Its_said_from_the_evening_before_until_the_day_is_over(string at, string now, bool time) =>
        Assert.Equal(time, BinReminders.IsTimeOut(D("2026-06-03"), TimeOnly.Parse(at, CultureInfo.InvariantCulture), Brisbane, At(now)));

    [Theory]
    [Setting("tablinum.bins_bring_in_at")]
    [InlineData("17:00", "2026-06-03 16:59", false)]
    [InlineData("17:00", "2026-06-03 17:00", true)]
    [InlineData("15:00", "2026-06-03 16:00", true)]
    [InlineData("17:00", "2026-06-04 17:00", false)]
    public void Bringing_them_in_is_said_on_the_day_alone(string at, string now, bool time) =>
        Assert.Equal(time, BinReminders.IsTimeIn(D("2026-06-03"), TimeOnly.Parse(at, CultureInfo.InvariantCulture), Brisbane, At(now)));

    private static BinDay Wednesday(bool isOut = false, string person = "", bool mine = false) => new()
    {
        Day = "2026-06-03", OutOn = "2026-06-02", Names = "Red and 2 yellow", IfFull = "Green", Out = isOut, PersonId = person, PersonName = person.Length > 0 ? "Alex" : "", IsMine = mine,
        Bins = { new BinOnDay { Name = "Red", Lid = "#d5224f", Count = 1 }, new BinOnDay { Name = "Yellow", Lid = "#f2be22", Count = 2 }, new BinOnDay { Name = "Green", Lid = "#27b981", Body = "#2b2e30", Count = 1, GardenWaste = true, OnlyIfFull = true } },
    };

    [Fact]
    [Setting("tablinum.bins_remind")]
    public void Needs_a_look_has_them_until_theyre_out_for_whose_turn_it_is()
    {
        IReadOnlyList<AttentionItem> For(BinDay day, TimeOnly? at = null, bool puts = true, bool remind = true) => BinParts.For(new() { Days = { day } }, remind ? at ?? new(18, 0) : null, Brisbane, At("2026-06-02 19:00"), puts, false);
        var one = Assert.Single(For(Wednesday()));
        Assert.Equal(("Bins out: red and 2 yellow", "Collected on Wednesday. Green only if full", "2026-06-03", "bins:2026-06-03"), (one.Title, one.Detail, one.Occasion, one.About));
        Assert.Single(For(Wednesday(person: "a", mine: true)));
        Assert.Empty(For(Wednesday(person: "a")));
        Assert.Empty(For(Wednesday(isOut: true)));
        Assert.Empty(For(Wednesday(), new(20, 0)));
        Assert.Empty(For(Wednesday(), puts: false));
        Assert.Empty(For(Wednesday(), remind: false));
        // Which day instead is asked of whoever sets them up.
        var off = new ListBinDaysResponse { Off = { new BinDayOff { Day = "2026-06-10", Names = "Red", Asks = true }, new BinDayOff { Day = "2026-06-17", Names = "Red" } } };
        Assert.Equal("/tablinum/bins/days/2026-06-10", Assert.Single(BinParts.For(off, null, Brisbane, At("2026-06-02 19:00"), true, true)).Path);
        Assert.Empty(BinParts.For(off, null, Brisbane, At("2026-06-02 19:00"), true, false));
    }

    [Theory]
    [Setting("tablinum.bins_calendar")]
    [InlineData(false, "2026-06-03", "Bins collected", "Red and 2 yellow. Green only if full. Out Tuesday night")]
    [InlineData(true, "2026-06-02", "Bins out", "Red and 2 yellow. Green only if full. Collected on Wednesday")]
    public void The_calendar_has_them_on_the_day_chosen_one_for_each_kind(bool night, string day, string title, string detail)
    {
        var item = BinParts.Dated(Wednesday(), night);
        Assert.Equal((D(day), title, detail), (item.Day, item.Title, item.Detail));
        Assert.Equal((AroundKind.Bins, true), (item.Around!.Kind, item.Around.GardenWaste));
        // Two yellow ones are one picture: how many is in the words.
        Assert.Equal([new("Red", "#d5224f"), new("Yellow", "#f2be22"), new("Green", "#27b981", "#2b2e30")], item.Around.Bins!);
    }

    [Fact]
    public void Bins_are_said_as_people_say_them()
    {
        Assert.Equal("Red", BinWords.Names([("Red", 1)]));
        Assert.Equal("Red, yellow and 2 green", BinWords.Names([("Red", 1), ("Yellow", 1), ("Green", 2)]));
        Assert.Equal("Food bin", BinWords.Bin("Food bin"));
        Assert.Equal("Green, only if full", BinWords.Which("", "Green"));
    }

    [Fact]
    public void The_usual_lids_are_the_real_ones() => Assert.Equal(["#d5224f", "#f2be22", "#27b981"], BinColours.Usual.Select(u => BinColours.Of(u.Name)));
}
