using System.Globalization;
using Foyer;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Things;
using Tablinum.Upkeep;
using Tablinum.Web;

namespace Tablinum.UnitTests;

public class RulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 27);

    [Fact]
    public void What_is_left_goes_to_the_soonest_job()
    {
        Need[] needs = [new("Change the oven filter", new(2027, 3, 1), 2), new("Change the fridge filter", new(2027, 1, 10), 1)];
        Assert.Null(Shortages.Of(3, needs));
        Assert.Equal(new Shortage(1, new(2027, 3, 1), "Change the oven filter"), Shortages.Of(2, needs));
        Assert.Equal(new Shortage(3, new(2027, 1, 10), "Change the fridge filter"), Shortages.Of(0, needs));
        Assert.Null(Shortages.Of(0, []));
    }

    [Theory]
    [InlineData("%PDF-1.7 ...", "application/pdf")]
    [InlineData("<html><script>alert(1)</script>", null)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'>", null)]
    [InlineData(" %PDF-1.7", null)]
    [InlineData("RIFF....WAVE", null)]
    [InlineData("RIFF....WEBP", "image/webp")]
    [InlineData("RIFF", null)]
    [InlineData("", null)]
    public void A_file_is_what_it_starts_with(string content, string? type) => Assert.Equal(type, PaperFiles.TypeOf(System.Text.Encoding.ASCII.GetBytes(content)));

    [Fact]
    public void Photos_by_their_first_bytes()
    {
        Assert.Equal("image/jpeg", PaperFiles.TypeOf([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Equal("image/png", PaperFiles.TypeOf([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]));
        Assert.Null(PaperFiles.TypeOf([0x89, 0x50, 0x4E, 0x47]));
    }

    [Theory]
    [InlineData("Manual", "application/pdf", "Manual.pdf")]
    [InlineData("../x\".html\r\nA: b", "image/png", "x--html--A- b.png")]
    [InlineData("...", "image/webp", "paper.webp")]
    public void A_download_has_a_plain_name(string name, string type, string file) => Assert.Equal(file, PaperFiles.FileName(name, type));

    [Theory]
    [InlineData("", 0)]
    [InlineData("240", 24000)]
    [InlineData("$1,149.00", 114900)]
    [InlineData("38.5", 3850)]
    [InlineData("38.505", null)]
    [InlineData("-5", null)]
    [InlineData("38,50", null)] // some write cents so; $3,850 it isn't
    [InlineData("1,14,900", null)]
    [InlineData("12,345,6", null)]
    [InlineData("1149,000", null)]
    [InlineData("12,345.60", 1234560)]
    [InlineData("$", null)]
    [InlineData("lots", null)]
    public void Money_as_typed(string typed, int? cents) => Assert.Equal(cents, Text.Cents(typed));

    /// <summary>The sign is the home's. It can be typed whichever it is, and no amount changes.</summary>
    [Fact]
    [Setting("home.currency_sign")]
    public void Money_has_the_homes_sign()
    {
        using var words = Foyer.Wording.For(new Chosen().With(Foyer.HouseSettings.Currency, "£"), default);
        Assert.Equal("£1,149.05", Text.Money(114905));
        Assert.Equal(24000, Text.Cents("£240"));
        Assert.Equal(24000, Text.Cents("€ 240"));
        Assert.Null(Text.Cents("£"));
    }

    [Fact]
    public void Said_plainly()
    {
        Assert.Equal("today", Text.Day(Today, Today));
        Assert.Equal("10 January", Text.Day(new DateOnly(2027, 1, 10), Today));
        Assert.Equal("14 March 2028", Text.Day(new DateOnly(2028, 3, 14), Today));
        Assert.Equal("Was due 20 December", Text.Due("2026-12-20", Today));
        Assert.Equal("Every 3 months", Text.Often(new Schedule { Every = new Every { Count = 3, Unit = Unit.Months } }));
        Assert.Equal("Every 2 years", Text.Often(new Schedule { Every = new Every { Count = 24, Unit = Unit.Months } }));
        Assert.Equal("Every week", Text.Often(new Schedule { Every = new Every { Count = 1, Unit = Unit.Weeks } }));
        Assert.Equal("Every 1 October", Text.Often(new Schedule { Yearly = new Yearly { Month = 10, Day = 1 } }));
        Assert.Equal("$240", Text.Money(24000));
        Assert.Equal("$1,149.05", Text.Money(114905));
        Assert.Equal("HEPA filter", Text.InSentence("HEPA filter"));
        Assert.Equal("water filter", Text.InSentence("Water filter"));
    }

    [Fact]
    public void Needs_a_look_is_for_whoever_would_do_something()
    {
        var now = new GetOverviewResponse
        {
            Today = "2026-12-27",
            Due = { new Job { Id = "a", Name = "Clean the filter", ThingName = "Dishwasher", NextDue = "2026-12-27", LastDone = "2026-09-24", Schedule = new Schedule { Every = new Every { Count = 3, Unit = Unit.Months } } } },
            WarrantiesEnding = { new WarrantyEnding { ThingId = "t", ThingName = "Dishwasher", Until = "2027-01-04" } },
            ToBuy = { new ToBuy { Name = "Rangehood filter", Size = "60 cm", ShortBy = 1, NeededBy = "2027-01-10", NeededFor = "Replace the filter" } },
        };
        var all = HouseAttention.For(now, true, true);
        Assert.Equal(["Clean the filter", "Dishwasher: warranty ends 4 January", "Buy 1 × rangehood filter, 60 cm"], all.Select(a => a.Title));
        Assert.Equal("Dishwasher. Every 3 months. Last done 24 September", all[0].Detail);
        Assert.Single(HouseAttention.For(now, false, false));
    }

    /// <summary>What someone cleared in Foyer is known by its path, title and occasion.</summary>
    [Fact]
    public void Whats_waiting_is_the_same_thing_from_day_to_day_but_once_when_its_late_and_until_it_comes_round_again()
    {
        static GetOverviewResponse On(string today, string due, int shortBy = 1) => new()
        {
            Today = today,
            Due = { new Job { Id = "a", Name = "Clean the filter", ThingName = "Dishwasher", NextDue = due, Schedule = new Schedule { Every = new Every { Count = 3, Unit = Unit.Months } } } },
            WarrantiesEnding = { new WarrantyEnding { ThingId = "t", ThingName = "Dishwasher", Until = "2026-12-29" } },
            ToBuy = { new ToBuy { ConsumableId = "c", Name = "Filter", ShortBy = shortBy, NeededBy = "2026-12-29", NeededFor = "Replace the filter" } },
        };
        static object[] Same(GetOverviewResponse now) => [.. HouseAttention.For(now, true, true).Select(a => (a.Path, a.Title, a.Occasion))];
        Assert.All(Same(On("2026-12-27", "2026-12-27")), a => Assert.NotNull((((string, string, string?))a).Item3));
        // The job is another once, the day after it was due. The rest isn't.
        Assert.NotEqual(Same(On("2026-12-27", "2026-12-27"))[0], Same(On("2026-12-28", "2026-12-27"))[0]);
        Assert.Equal(Same(On("2026-12-27", "2026-12-27"))[1..], Same(On("2026-12-28", "2026-12-27"))[1..]);
        Assert.Equal(Same(On("2026-12-28", "2026-12-27")), Same(On("2026-12-29", "2026-12-27")));
        Assert.Equal(Same(On("2026-12-28", "2026-12-27"))[0], Same(On("2027-02-01", "2026-12-27"))[0]);
        // More to buy is something new, with the title that counts them or without.
        Assert.NotEqual(HouseAttention.For(On("2026-12-27", "2026-12-27"), true, true)[2].Occasion, HouseAttention.For(On("2026-12-27", "2026-12-27", 2), true, true)[2].Occasion);
        Assert.NotEqual(Same(On("2026-12-27", "2026-12-27"))[0], Same(On("2027-03-27", "2027-03-27"))[0]);
        Assert.StartsWith("That's tomorrow.", HouseAttention.For(On("2026-12-28", "2026-12-27"), true, true)[1].Detail);
    }

    [Theory]
    [InlineData("2026-12-26T06:59:00Z", false)]
    [InlineData("2026-12-26T07:00:00Z", true)] // 5 pm in Brisbane, the day before
    [InlineData("2026-12-26T18:59:00Z", true)]
    [InlineData("2026-12-26T19:00:00Z", false)] // too late to be worth saying
    public void A_reminder_has_its_moment(string now, bool time) =>
        Assert.Equal(time, Reminders.IsTime(Today, new NotificationLead(1, new TimeOnly(17, 0)), TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"), DateTimeOffset.Parse(now, CultureInfo.InvariantCulture), TablinumSettings.StillWorth.Usually()));

    [Theory]
    [InlineData("2026-12-19T22:59:00Z", false)]
    [InlineData("2026-12-19T23:00:00Z", true)] // 9 am in Brisbane, a week before
    [InlineData("2026-12-23T03:00:00Z", true)] // ran short days after that
    [InlineData("2026-12-23T12:00:00Z", false)] // 10 pm: in the morning
    [InlineData("2026-12-23T22:00:00Z", true)]
    [InlineData("2026-12-27T09:59:00Z", true)] // the day itself
    [InlineData("2026-12-27T22:00:00Z", false)] // gone
    public void Whats_to_buy_is_said_whenever_its_found_out(string now, bool time) =>
        Assert.Equal(time, Reminders.IsTimeToBuy(Today, new NotificationLead(7, new TimeOnly(9, 0)), TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"), DateTimeOffset.Parse(now, CultureInfo.InvariantCulture), TablinumSettings.LateFrom.Usually(), TablinumSettings.LateUntil.Usually()));

    [Fact]
    public void A_reminder_at_a_time_the_clocks_skip_comes_after() =>
        // Sydney's clocks went from 2:00 to 3:00 on 4 October 2026.
        Assert.Equal(new DateTimeOffset(2026, 10, 3, 16, 0, 0, TimeSpan.Zero), Reminders.At(new DateOnly(2026, 10, 4), new NotificationLead(0, new TimeOnly(2, 30)), TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney")));

    /// <summary>"Due tomorrow", cleared, leaves the job on the list on its day. On the day the two are one.</summary>
    [Fact]
    public void A_job_told_ahead_isnt_the_day_itself()
    {
        var day = new DateOnly(2026, 12, 28);
        Assert.Equal("2026-12-28", AttentionItem.When(day, day));
        Assert.Equal("2026-12-28 overdue", AttentionItem.When(day, day.AddDays(1)));
        Assert.NotEqual("2026-12-28", AttentionItem.When(day, day.AddDays(-1)));
        var waiting = HouseAttention.For(new GetOverviewResponse { Today = "2026-12-28", Due = { new Job { Id = "one", Name = "Clean it", NextDue = "2026-12-28" } } }, false, false).Single();
        Assert.Equal((Reminders.About("one"), AttentionItem.When(day, day)), (waiting.About, waiting.Occasion));
        // What to buy is on the list as it is.
        Assert.Equal(TimeSpan.Zero, Reminders.BuyFirst.Listed);
    }
}
