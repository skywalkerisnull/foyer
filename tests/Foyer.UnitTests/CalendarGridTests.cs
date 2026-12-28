using System.Security.Claims;
using Foyer.Host.Parts;
using Foyer.Host.Calendar;
using Foyer.Host.Home;
using Foyer.Contracts.Home.V1;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

/// <summary>Where things go on a month and a week: bars, overlaps, midnight, and weeks that start on any day.</summary>
public sealed class CalendarGridTests
{
    private static readonly DateOnly Monday = new(2026, 12, 21);
    public static TheoryData<DayOfWeek> EveryDay => [.. System.Enum.GetValues<DayOfWeek>()];

    private static Placed Days(int id, int first, int last) => new(id, Monday.AddDays(first), Monday.AddDays(last));
    private static Placed Timed(int id, int day, string from, string to, int endsAfter = 0)
    {
        var (starts, ends) = (Monday.AddDays(day).ToDateTime(TimeOnly.Parse(from)), Monday.AddDays(day + endsAfter).ToDateTime(TimeOnly.Parse(to)));
        return new(id, Monday.AddDays(day), DateOnly.FromDateTime(ends > starts ? ends.AddTicks(-1) : ends), starts, ends, ends - starts);
    }

    private static string Say(Bar b) => $"{b.Id}:{b.Column}+{b.Span}@{b.Lane}{(b.Before ? "<" : "")}{(b.After ? ">" : "")}";
    private static string Say(Block b) => $"{b.Id}:{b.Column} {b.From}-{b.To} {b.Lane}/{b.Lanes}";

    [Theory, MemberData(nameof(EveryDay))]
    public void A_month_is_whole_weeks_from_the_day_they_start_on(DayOfWeek starts)
    {
        for (var month = new DateOnly(2026, 1, 1); month.Year < 2029; month = month.AddMonths(1))
        {
            var weeks = CalendarGrid.Weeks(month, starts);
            Assert.InRange(weeks.Count, 4, 6);
            Assert.All(weeks, w => Assert.Equal(starts, w.DayOfWeek));
            // The 1st is in the first row and the last day in the last: no row is all another month's.
            Assert.InRange(month.DayNumber - weeks[0].DayNumber, 0, 6);
            Assert.InRange(month.AddMonths(1).AddDays(-1).DayNumber - weeks[^1].DayNumber, 0, 6);
        }
    }

    /// <summary>August 2026 begins on a Saturday and has 31 days.</summary>
    [Theory]
    [InlineData(DayOfWeek.Monday, 6)]
    [InlineData(DayOfWeek.Sunday, 6)]
    [InlineData(DayOfWeek.Tuesday, 5)]
    [InlineData(DayOfWeek.Saturday, 5)]
    public void How_many_rows_depends_on_the_day(DayOfWeek starts, int rows) => Assert.Equal(rows, CalendarGrid.Weeks(new(2026, 8, 1), starts).Count);

    [Fact]
    public void A_short_month_can_be_four_rows() => Assert.Equal(4, CalendarGrid.Weeks(new(2027, 2, 1), DayOfWeek.Monday).Count);

    [Theory]
    [InlineData(DayOfWeek.Monday, "2026-12-28")]
    [InlineData(DayOfWeek.Tuesday, "2026-12-29")]
    [InlineData(DayOfWeek.Wednesday, "2026-12-30")]
    [InlineData(DayOfWeek.Thursday, "2026-12-31")]
    [InlineData(DayOfWeek.Friday, "2027-01-01")]
    [InlineData(DayOfWeek.Saturday, "2026-12-26")]
    [InlineData(DayOfWeek.Sunday, "2026-12-27")]
    public void The_week_new_year_is_in_starts_on_the_day_chosen(DayOfWeek starts, string first)
    {
        Assert.Equal(DateOnly.Parse(first), IWeeks.StartOf(new(2027, 1, 1), starts));
        // January's first row is December's last.
        Assert.Equal(DateOnly.Parse(first), CalendarGrid.Weeks(new(2027, 1, 1), starts)[0]);
    }

    /// <summary>All of this month's grid is read, on its last day and wherever weeks start.</summary>
    [Theory, MemberData(nameof(EveryDay))]
    public void This_months_grid_is_never_out_of_reach(DayOfWeek starts)
    {
        for (var today = new DateOnly(2026, 1, 1); today.Year < 2028; today = today.AddDays(1))
        {
            var weeks = CalendarGrid.Weeks(today, starts);
            Assert.True(CalendarReader.Covers(weeks[0], today) && CalendarReader.Covers(weeks[^1].AddDays(6), today), $"{today}");
            Assert.True(weeks.Count * 7 <= IDates.MostDays - 2);
        }

        Assert.False(CalendarReader.Covers(Monday.AddDays(-CalendarReader.Back), Monday));
        Assert.False(CalendarReader.Covers(Monday.AddDays(CalendarReader.Ahead - 1), Monday));
    }

    [Theory, MemberData(nameof(EveryDay))]
    public void A_bar_is_split_where_the_week_ends(DayOfWeek starts)
    {
        // Ten days are in two weeks or three, and every one of them has its piece.
        var ten = Days(1, 0, 9);
        var rows = Enumerable.Range(0, 3).Select(w => CalendarGrid.Week([ten], IWeeks.StartOf(Monday, starts).AddDays(7 * w))).Where(r => r.Bars.Count > 0).ToList();
        Assert.Equal(10, rows.Sum(r => r.Bars.Single().Span));
        Assert.Equal((false, true), (rows[0].Bars[0].Before, rows[^1].Bars[0].Before));
        Assert.Equal((true, false), (rows[0].Bars[0].After, rows[^1].Bars[0].After));
        Assert.All(rows.Skip(1), r => Assert.Equal(0, r.Bars[0].Column));
    }

    [Fact]
    public void Bars_are_straight_and_over_each_days_own_in_the_order_given()
    {
        // Camping goes over the middle of the week; the school holidays began before it and go on after.
        var row = CalendarGrid.Week([Days(1, 2, 2), Days(2, 2, 2), Days(3, 2, 4), Days(4, -5, 20), Days(5, 6, 6)], Monday);
        Assert.Equal(["4:0+7@0<>", "3:2+3@1", "1:2+1@2", "2:2+1@3", "5:6+1@1"], row.Bars.Select(Say));
        Assert.Equal([1, 1, 4, 2, 2, 1, 2], row.Counts);
        Assert.All(row.More, m => Assert.Equal(0, m));
    }

    [Fact]
    public void What_theres_no_room_for_is_counted_on_each_day()
    {
        var row = CalendarGrid.Week([.. Enumerable.Range(0, 8).Select(i => Days(i, 3, 3)), Days(8, 2, 4)], Monday, 3);
        Assert.Equal(["8:2+3@0", "0:3+1@1", "1:3+1@2"], row.Bars.Select(Say));
        Assert.Equal((9, 6), (row.Counts[3], row.More[3]));
        Assert.Equal((1, 0), (row.Counts[2], row.More[2]));
        // A bar there's no room for is missed on all its days, not only the first.
        Assert.Equal([1, 1, 1, 0, 0, 0, 0], CalendarGrid.Week([Days(1, 0, 6), Days(2, 0, 5), Days(3, 0, 2)], Monday, 2).More);
    }

    [Fact]
    public void Things_at_the_same_time_are_side_by_side()
    {
        var blocks = CalendarGrid.Blocks([Timed(1, 0, "09:00", "11:00"), Timed(2, 0, "10:00", "12:00"), Timed(3, 0, "11:00", "12:00"), Timed(4, 0, "12:00", "13:00"), Timed(5, 1, "09:00", "10:00")], Monday);
        // The third has the first's place, since that one's over. The fourth starts as they all end: it has the whole width.
        Assert.Equal(["1:0 540-660 0/2", "2:0 600-720 1/2", "3:0 660-720 0/2", "4:0 720-780 0/1", "5:1 540-600 0/1"], blocks.Select(Say));
    }

    [Fact]
    public void Over_midnight_its_in_both_days_and_until_midnight_only_in_one()
    {
        Assert.Equal(["1:4 1320-1440 0/1", "1:5 0-90 0/1"], CalendarGrid.Blocks([Timed(1, 4, "22:00", "01:30", 1)], Monday).Select(Say));
        Assert.Equal(["1:4 1320-1440 0/1"], CalendarGrid.Blocks([Timed(1, 4, "22:00", "00:00", 1)], Monday).Select(Say));
        // Into this week from the last, and out of it.
        Assert.Equal(["1:0 0-90 0/1", "2:6 1320-1440 0/1"], CalendarGrid.Blocks([Timed(1, -1, "22:00", "01:30", 1), Timed(2, 6, "22:00", "01:30", 1)], Monday).Select(Say));
    }

    [Fact]
    public void A_short_one_can_still_be_pressed_and_one_with_no_end_has_a_place()
    {
        Assert.Equal(["1:0 540-585 0/1", "2:1 1395-1440 0/1"], CalendarGrid.Blocks([Timed(1, 0, "09:00", "09:05"), Timed(2, 1, "23:50", "23:55")], Monday).Select(Say));
        Assert.Equal(["3:2 1080-1125 0/1"], CalendarGrid.Blocks([new(3, Monday.AddDays(2), Monday.AddDays(2), Monday.AddDays(2).ToDateTime(new(18, 0)))], Monday).Select(Say));
    }

    [Fact]
    public void A_day_or_longer_goes_over_the_hours()
    {
        Placed[] all = [Days(1, 0, 0), Timed(2, 1, "09:00", "09:00", 1), Timed(3, 1, "09:00", "08:00", 1)];
        Assert.Equal([true, true, false], all.Select(p => p.IsWhole));
        Assert.All(CalendarGrid.Blocks(all, Monday), b => Assert.Equal(3, b.Id));
    }

    /// <summary>Melbourne's clocks go forward on 4 October 2026 and back on 5 April 2026.</summary>
    [Fact]
    public void When_the_clocks_change_its_drawn_by_the_clock_on_the_wall()
    {
        var melbourne = TimeZoneInfo.FindSystemTimeZoneById("Australia/Melbourne");
        static CalendarEntry Entry(string day, string from, string to) => new() { FirstDay = day, LastDay = day, StartTime = DateTimeOffset.Parse(from).ToTimestamp(), EndTime = DateTimeOffset.Parse(to).ToTimestamp() };
        // From 1:30 to 3:30 by the clock, and an hour long.
        var forward = CalendarLook.Place(Entry("2026-10-04", "2026-10-03T15:30:00Z", "2026-10-03T16:30:00Z"), 1, melbourne, null, 1);
        Assert.Equal(["1:0 90-210 0/1"], CalendarGrid.Blocks([forward.At], new(2026, 10, 4)).Select(Say));
        Assert.Equal("1:30 am to 3:30 am", CalendarLook.When(forward, new(2026, 10, 4)));
        // From 2:45 the first time round to 2:45 the second: an hour, though the clock says none.
        var hour = CalendarLook.Place(Entry("2026-04-05", "2026-04-04T15:45:00Z", "2026-04-04T16:45:00Z"), 1, melbourne, null, 1);
        Assert.Equal(["1:0 165-225 0/1"], CalendarGrid.Blocks([hour.At], new(2026, 4, 5)).Select(Say));
        // And to 2:15 the second time: half an hour, which ends by the clock before it began.
        var back = CalendarLook.Place(Entry("2026-04-05", "2026-04-04T15:45:00Z", "2026-04-04T16:15:00Z"), 1, melbourne, null, 1);
        Assert.Equal(["1:0 165-210 0/1"], CalendarGrid.Blocks([back.At], new(2026, 4, 5)).Select(Say));
        // Midnight to midnight that day is 25 hours, and it's still a day.
        Assert.True(CalendarLook.Place(Entry("2026-04-05", "2026-04-04T13:00:00Z", "2026-04-05T14:00:00Z"), 1, melbourne, null, 1).At.IsWhole);
    }

    [Fact]
    public void The_hours_shown_reach_whatever_is_on_and_now()
    {
        Assert.Equal((7, 21), CalendarGrid.Hours([], null, false));
        Assert.Equal((7, 21), CalendarGrid.Hours([], 600, false));
        Assert.Equal((5, 23), CalendarGrid.Hours(CalendarGrid.Blocks([Timed(1, 0, "05:30", "06:30"), Timed(2, 1, "20:00", "22:15")], Monday), null, false));
        Assert.Equal((7, 24), CalendarGrid.Hours([], 23 * 60 + 5, false));
        Assert.Equal((0, 24), CalendarGrid.Hours([], null, true));
    }

    private static CalendarLook Look(CalendarViews view, DateOnly first, DayOfWeek starts = DayOfWeek.Monday) => new(view, first, first, new(2026, 12, 28, 15, 0, 0), starts, false, TimeZoneInfo.Utc, []);

    [Fact]
    public void A_period_is_said_as_people_say_it()
    {
        Assert.Equal("December 2026", Look(CalendarViews.Month, new(2026, 12, 1)).Period);
        Assert.Equal("21 to 27 December 2026", Look(CalendarViews.Week, new(2026, 12, 21)).Period);
        Assert.Equal("30 November to 6 December 2026", Look(CalendarViews.Week, new(2026, 11, 30)).Period);
        Assert.Equal("28 December 2026 to 3 January 2027", Look(CalendarViews.List, new(2026, 12, 28)).Period);
    }

    [Fact]
    public void Previous_and_next_go_by_the_view_and_over_the_year()
    {
        Assert.Equal(("/calendar?view=month&first=2026-11-01", "/calendar?view=month&first=2027-01-01"), (Look(CalendarViews.Month, new(2026, 12, 1)).Previous, Look(CalendarViews.Month, new(2026, 12, 1)).Next));
        Assert.Equal(("/calendar?view=week&first=2026-12-21", "/calendar?view=week&first=2027-01-04"), (Look(CalendarViews.Week, new(2026, 12, 28)).Previous, Look(CalendarViews.Week, new(2026, 12, 28)).Next));
    }

    [Theory, MemberData(nameof(EveryDay))]
    public void Another_view_has_the_day_chosen_in_it(DayOfWeek starts)
    {
        var look = Look(CalendarViews.List, new(2027, 1, 1), starts);
        foreach (var view in System.Enum.GetValues<CalendarViews>()) Assert.Equal($"/calendar?view={CalendarLook.NameOf(view)}&day=2027-01-01", look.As(view));
        // The page finds where it begins by the day.
        var (from, to) = CalendarLook.DaysOf(CalendarViews.Week, CalendarLook.FirstOf(CalendarViews.Week, look.Day, starts), starts);
        Assert.True(from.DayOfWeek == starts && from <= look.Day && look.Day <= to);
    }

    [Fact]
    public void A_day_says_how_many_and_never_looks_free_when_its_not_read()
    {
        var look = Look(CalendarViews.Month, new(2026, 12, 1));
        Assert.Equal("Friday 18 December, nothing on", look.Sums(new(2026, 12, 18), 0));
        Assert.Equal("Today, Monday 28 December, 1 thing on", look.Sums(new(2026, 12, 28), 1));
        Assert.Equal("Wednesday 1 September, appointments not read", look.Sums(new(2027, 9, 1), 0));
        Assert.Equal("Wednesday 1 September, 3 things on, appointments not read", look.Sums(new(2027, 9, 1), 3));
        Assert.Equal("Nothing on.", look.Nothing(new(2026, 12, 18)));
        look = look with { Unsure = new HashSet<DateOnly> { new(2026, 12, 18) } };
        Assert.Equal("Friday 18 December, nothing on that could be read", look.Sums(new(2026, 12, 18), 0));
        Assert.Equal("Nothing on that could be read.", look.Nothing(new(2026, 12, 18)));
        Assert.Equal("Nothing on.", look.Nothing(new(2026, 12, 19)));
        Assert.Equal("Appointments aren't read this far away.", look.Nothing(new(2027, 9, 1)));
    }

    /// <summary>A copy has the days it was read for, not those of today; one from before Foyer started may be an older version's, which went back a week.</summary>
    [Theory]
    [InlineData("2026-12-28T00:00:00Z", "2026-11-14", "2027-03-29")]
    [InlineData("2026-12-08T00:00:00Z", "2026-10-25", "2027-03-09")]
    [InlineData("2026-12-01T00:00:00Z", "2026-11-25", "2027-03-02")]
    public void An_old_copy_reaches_as_far_as_when_it_was_read(string read, string first, string last)
    {
        var (at, began, brisbane) = (DateTimeOffset.Parse(read), DateTimeOffset.Parse("2026-12-05T00:00:00Z"), TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane"));
        bool Has(DateOnly day) => CalendarReach.Has(day, at, began, brisbane);
        var (from, to) = (DateOnly.Parse(first), DateOnly.Parse(last));
        for (var day = from; day <= to; day = day.AddDays(1)) Assert.True(Has(day), $"{day}");
        Assert.False(Has(from.AddDays(-1)));
        Assert.False(Has(to.AddDays(1)));
    }

    /// <summary>What was read a moment ago has every day that's said to be read, wherever they are.</summary>
    [Theory, InlineData("Australia/Brisbane"), InlineData("Pacific/Kiritimati"), InlineData("Pacific/Pago_Pago"), InlineData("Europe/London")]
    public void A_new_copy_has_every_day_thats_read(string id)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        for (var hour = 0; hour < 24; hour++)
        {
            var at = new DateTimeOffset(2026, 12, 28, hour, 30, 0, TimeSpan.Zero);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
            for (var day = today.AddDays(-60); day < today.AddDays(120); day = day.AddDays(1)) if (CalendarReader.Covers(day, today)) Assert.True(CalendarReach.Has(day, at, at, zone), $"{at} {day}");
        }
    }

    [Theory]
    [InlineData("2026-12-18", "2026-12-18", "2026-12-18T00:00:00Z", "2026-12-19T00:00:00Z", "Friday 18 December, All day")]
    [InlineData("2026-12-18", "2026-12-19", "2026-12-18T00:00:00Z", "2026-12-20T00:00:00Z", "Friday 18 December to Saturday 19 December")]
    public void Midnight_to_midnight_is_all_day(string first, string last, string from, string to, string whole)
    {
        var one = CalendarLook.Place(new() { FirstDay = first, LastDay = last, StartTime = DateTimeOffset.Parse(from).ToTimestamp(), EndTime = DateTimeOffset.Parse(to).ToTimestamp(), Title = "Fair" }, 0, TimeZoneInfo.Utc, null, 2);
        Assert.Equal(("All day", "All day", whole, ""), (CalendarLook.When(one, DateOnly.Parse(first)), CalendarLook.When(one, DateOnly.Parse(last)), CalendarLook.Whole(one), CalendarLook.Begins(one)));
        Assert.True(one.At.IsWhole);
        // Nothing long at midnight still has its time.
        var brief = CalendarLook.Place(new() { FirstDay = first, LastDay = first, StartTime = DateTimeOffset.Parse(from).ToTimestamp(), EndTime = DateTimeOffset.Parse(from).ToTimestamp(), Title = "Post" }, 0, TimeZoneInfo.Utc, null, 2);
        Assert.Equal(("12:00 am", false), (CalendarLook.When(brief, DateOnly.Parse(first)), brief.At.IsWhole));
    }

    /// <summary>The day the clocks go forward has 23 hours, and is still all day.</summary>
    [Fact]
    public void Midnight_to_midnight_is_all_day_when_the_clocks_go_forward()
    {
        var one = CalendarLook.Place(new() { FirstDay = "2026-10-04", LastDay = "2026-10-04", StartTime = DateTimeOffset.Parse("2026-10-03T14:00:00Z").ToTimestamp(), EndTime = DateTimeOffset.Parse("2026-10-04T13:00:00Z").ToTimestamp() }, 0, TimeZoneInfo.FindSystemTimeZoneById("Australia/Melbourne"), null, 2);
        Assert.Equal(("All day", true), (CalendarLook.When(one, new(2026, 10, 4)), one.At.IsWhole));
    }

    [Fact]
    public void What_is_only_busy_says_no_more_and_its_days_are_said_whole()
    {
        var one = CalendarLook.Place(new() { FirstDay = "2026-12-18", LastDay = "2026-12-19", StartTime = DateTimeOffset.Parse("2026-12-18T22:00:00Z").ToTimestamp(), EndTime = DateTimeOffset.Parse("2026-12-19T01:00:00Z").ToTimestamp(), PersonName = "Sam" }, 0, TimeZoneInfo.Utc, null, 2);
        Assert.Equal("Busy", CalendarLook.Name(one.Entry));
        Assert.Equal("Friday 18 December, 10:00 pm to Saturday 19 December, 1:00 am", CalendarLook.Whole(one));
        Assert.Equal(("From 10:00 pm", "Until 1:00 am"), (CalendarLook.When(one, new(2026, 12, 18)), CalendarLook.When(one, new(2026, 12, 19))));
        Assert.Contains("--p2", one.Colours);
    }

    /// <summary>It's read each time, so changing it needs no restart. Someone who hasn't chosen has the household's, and something it can't be is Monday.</summary>
    [Fact, Foyer.Tests.Setting("home.week_starts")]
    public async Task Weeks_start_on_what_was_chosen()
    {
        var reader = new SettingsReader(new ModuleSet([], new ConfigurationBuilder().Build()));
        IWeeks weeks = new HouseWeeks(reader);
        ClaimsPrincipal robin = new(new ClaimsIdentity([new("sub", "robin")])), juno = new(new ClaimsIdentity([new("sub", "juno")]));
        var id = Guid.CreateVersion7();
        async Task HasAsync(string? home, string? own, DayOfWeek homes, DayOfWeek theirs)
        {
            var rows = new List<KeptSetting> { new(HouseWeeks.Setting.Id, From.Household, null, "", new(home)), new(HouseWeeks.Setting.Id, From.Person, id, "", new(own)) };
            reader.TakeUp(new(rows, new Dictionary<string, Guid> { ["robin"] = id }));
            Assert.Equal((homes, theirs, homes, homes), (weeks.Home, await weeks.OfAsync(robin, TestContext.Current.CancellationToken), await weeks.OfAsync(juno, TestContext.Current.CancellationToken), await weeks.OfAsync(new(), TestContext.Current.CancellationToken)));
        }

        Assert.Equal(DayOfWeek.Monday, weeks.Home);
        Assert.Equal(System.Enum.GetNames<DayOfWeek>().Order(), HouseWeeks.Setting.Choices!.Select(c => c.Value).Order());
        foreach (var day in System.Enum.GetValues<DayOfWeek>()) await HasAsync(day.ToString(), null, day, day);
        await HasAsync("Saturday", "Sunday", DayOfWeek.Saturday, DayOfWeek.Sunday);
        await HasAsync("Someday", "Someday", DayOfWeek.Monday, DayOfWeek.Monday);
    }
}
