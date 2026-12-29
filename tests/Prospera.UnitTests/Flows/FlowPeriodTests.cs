using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Flows;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Flows;

/// <summary>The times that end on a date: their days, their addresses, and which one the page opens on.</summary>
public class FlowPeriodTests
{
    private static readonly DateOnly Today = new(2026, 12, 29), First = new(2000, 1, 1);

    private static FlowDates UpTo(FlowPeriod period, DateOnly date, DateOnly? today = null, int? day = null) => FlowDates.UpTo(period, date, today ?? Today, First, day ?? date.Day);

    [Fact]
    public void Each_ends_today()
    {
        Assert.Equal((new DateOnly(2026, 11, 25), Today), Days(UpTo(FlowPeriod.FiveWeeks, Today)));
        Assert.Equal((new DateOnly(2026, 12, 2), Today), Days(UpTo(FlowPeriod.FourWeeks, Today)));
        Assert.Equal((new DateOnly(2026, 11, 30), Today), Days(UpTo(FlowPeriod.MonthToDate, Today)));
        Assert.All([FlowPeriod.FiveWeeks, FlowPeriod.FourWeeks, FlowPeriod.MonthToDate], p => Assert.Equal((true, null), (UpTo(p, Today).Ongoing, UpTo(p, Today).Later)));
    }

    [Theory]
    [InlineData("2026-03-31", "2026-03-01")] // February has no 31st: its last day
    [InlineData("2028-03-31", "2028-03-01")] // the 29th is
    [InlineData("2028-03-29", "2028-03-01")]
    [InlineData("2027-03-29", "2027-03-01")]
    [InlineData("2028-02-29", "2028-01-30")]
    [InlineData("2027-02-28", "2027-01-29")]
    [InlineData("2026-05-31", "2026-05-01")]
    [InlineData("2027-01-15", "2026-12-16")]
    [InlineData("2027-01-31", "2027-01-01")]
    public void A_month_to_a_date_begins_after_the_same_date_a_month_earlier(string date, string from) =>
        Assert.Equal((DateOnly.Parse(from, null), DateOnly.Parse(date, null)), Days(UpTo(FlowPeriod.MonthToDate, DateOnly.Parse(date, null))));

    /// <summary>From every day of five years, three years back and on again: each day once, and the same times on the way back.</summary>
    [Theory]
    [InlineData(FlowPeriod.FiveWeeks, 35)]
    [InlineData(FlowPeriod.FourWeeks, 28)]
    [InlineData(FlowPeriod.MonthToDate, null)]
    public void Stepping_back_and_on_leaves_no_day_out_and_has_none_twice(FlowPeriod period, int? length)
    {
        for (var today = new DateOnly(2026, 1, 1); today.Year < 2031; today = today.AddDays(1))
        {
            var seen = new List<FlowDates> { UpTo(period, today, today) };
            while (seen[^1].From > today.AddYears(-3))
            {
                var before = UpTo(period, seen[^1].Earlier!.Value, today, today.Day);
                Assert.Equal(seen[^1].From.AddDays(-1), before.To);
                Assert.Equal(seen[^1].EarlierFrom, before.From);
                Assert.Equal(seen[^1].To, before.Later);
                Assert.False(before.Ongoing);
                seen.Add(before);
            }

            Assert.All(seen, d => Assert.True(length is { } days ? d.To.DayNumber - d.From.DayNumber + 1 == days : d.To.DayNumber - d.From.DayNumber + 1 is >= 28 and <= 31));
        }
    }

    [Fact]
    public void It_leads_to_none_that_is_still_to_come_or_from_before_the_records()
    {
        // The next would end on 2 January.
        Assert.Null(UpTo(FlowPeriod.FiveWeeks, new(2026, 11, 28)).Later);
        Assert.Equal(Today, UpTo(FlowPeriod.FiveWeeks, new(2026, 11, 24)).Later);
        var from = new DateOnly(2026, 11, 25);
        Assert.Null(FlowDates.UpTo(FlowPeriod.FiveWeeks, Today, Today, from, 29).Earlier);
        Assert.Equal((from.AddDays(-1), from.AddDays(-35)), (FlowDates.UpTo(FlowPeriod.FiveWeeks, Today, Today, from.AddDays(-1), 29).Earlier, FlowDates.UpTo(FlowPeriod.FiveWeeks, Today, Today, from.AddDays(-1), 29).EarlierFrom));
        Assert.Null(FlowDates.UpTo(FlowPeriod.MonthToDate, Today, Today, null, 29).Earlier);
    }

    [Fact]
    public void What_is_planned_is_as_long_a_time_from_today()
    {
        Assert.Equal((Today, new DateOnly(2027, 2, 1)), FlowDates.Coming(FlowPeriod.FiveWeeks, Today));
        Assert.Equal((Today, new DateOnly(2027, 1, 25)), FlowDates.Coming(FlowPeriod.FourWeeks, Today));
        Assert.Equal((Today, new DateOnly(2027, 1, 28)), FlowDates.Coming(FlowPeriod.MonthToDate, Today));
        Assert.Equal((new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 27)), FlowDates.Coming(FlowPeriod.MonthToDate, new(2027, 1, 31)));
    }

    [Theory]
    [InlineData("", "", FlowPeriod.FiveWeeks)]
    [InlineData("?date=2026-11-09", "?period=month&date=2026-11-09", FlowPeriod.Month)] // as it was before there were other lengths
    [InlineData("?pay=6f1c2f3e-0000-4000-8000-000000000001", "?pay=6f1c2f3e-0000-4000-8000-000000000001", FlowPeriod.PayCycle)]
    [InlineData("?pay=6f1c2f3e-0000-4000-8000-000000000001&date=2026-11-09", "?pay=6f1c2f3e-0000-4000-8000-000000000001&date=2026-11-09", FlowPeriod.PayCycle)]
    [InlineData("?pay=nonsense&date=nonsense", "", FlowPeriod.FiveWeeks)]
    [InlineData("?period=nonsense", "", FlowPeriod.FiveWeeks)]
    [InlineData("?period=28-days&date=2026-12-29", "?period=28-days&date=2026-12-29", FlowPeriod.FourWeeks)]
    [InlineData("?period=to-date&date=2027-02-28&day=31", "?period=to-date&date=2027-02-28&day=31", FlowPeriod.MonthToDate)]
    [InlineData("?period=to-date&date=2027-02-27&day=31", "?period=to-date&date=2027-02-27", FlowPeriod.MonthToDate)] // no month ends there
    [InlineData("?period=to-date&date=2027-02-28&day=99", "?period=to-date&date=2027-02-28", FlowPeriod.MonthToDate)]
    [InlineData("?period=5-weeks&date=2027-02-28&day=31", "?period=5-weeks&date=2027-02-28", FlowPeriod.FiveWeeks)]
    public void An_address_says_which_time_it_is(string address, string again, FlowPeriod period)
    {
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(address);

        var time = FlowTime.Read(One("period"), One("pay"), One("date"), One("day"), FlowPeriods.All[0]);

        Assert.Equal(period, time.Ask().Period);
        Assert.Equal(FlowText.Page + (again.Length == 0 ? "?period=5-weeks" : again), FlowText.Url(time));

        string? One(string name) => query.TryGetValue(name, out var value) ? value.ToString() : null;
    }

    [Fact]
    public void An_address_opened_later_is_still_the_same_days()
    {
        var flow = new GetFlowResponse { Period = FlowPeriod.MonthToDate, From = new DateOnly(2027, 2, 1).ToProto(), To = new DateOnly(2027, 2, 28).ToProto(), Ongoing = true, DayOfMonth = 31 };
        Assert.Equal("/prospera/flow?period=to-date&date=2027-02-28&day=31", FlowText.Url(FlowTime.Of(flow)));
        flow.Period = FlowPeriod.FiveWeeks;
        Assert.Equal("/prospera/flow?period=5-weeks&date=2027-02-28&account=a&view=planned", FlowText.Url(FlowTime.Of(flow) with { Day = 0 }, planned: true, account: "a"));
    }

    [Theory]
    [InlineData("2026-11-25", "2026-12-29", "25 Nov to 29 Dec")]
    [InlineData("2025-11-25", "2025-12-29", "25 Nov to 29 Dec 2025")]
    [InlineData("2026-12-05", "2027-01-08", "5 Dec 2026 to 8 Jan 2027")]
    public void The_heading_is_the_dates(string from, string to, string said) => Assert.Equal(said, FlowText.Span(DateOnly.Parse(from, null), DateOnly.Parse(to, null), 2026));

    /// <summary>It is a person's or a screen's, and never the home's.</summary>
    [Fact, Setting("prospera.flow_opens")]
    public void The_page_opens_on_what_was_last_chosen_on_the_screen_then_on_the_persons_own()
    {
        var context = new DefaultHttpContext();
        Assert.Equal(FlowPeriod.FiveWeeks, FlowPeriods.OpensOn(new Chosen(), context).Period);
        var theirs = new Chosen().With(ProsperaSettings.FlowOpens, "to-date");
        Assert.Equal(FlowPeriod.MonthToDate, FlowPeriods.OpensOn(theirs, context).Period);

        FlowPeriods.Save(context, "28-days");
        var kept = context.Response.Headers.SetCookie.ToString();
        Assert.StartsWith("prospera.flow-period=28-days;", kept, StringComparison.Ordinal);
        context.Request.Headers.Cookie = kept.Split(';')[0];
        Assert.Equal(FlowPeriod.FourWeeks, FlowPeriods.OpensOn(theirs, context).Period);
        context.Request.Headers.Cookie = "prospera.flow-period=nonsense";
        Assert.Equal(FlowPeriod.MonthToDate, FlowPeriods.OpensOn(theirs, context).Period);

        Assert.Equal((SettingLevel.Person, SettingLevel.Device), (ProsperaSettings.FlowOpens.Highest, ProsperaSettings.FlowOpens.Lowest));
        Assert.Throws<InvalidOperationException>(() => Usual.Home.Get(ProsperaSettings.FlowOpens));
    }

    private const string Pay = "6f1c2f3e-0000-4000-8000-000000000001";

    /// <summary>It isn't one of the setting's values: where it can't be shown, the page opens on the person's own.</summary>
    [Fact]
    public void A_pay_chosen_in_the_menu_is_kept_beside_the_lengths()
    {
        var context = new DefaultHttpContext();
        Assert.Equal("", FlowPeriods.PayIn(context));
        FlowPeriods.Save(context, Pay);
        context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
        Assert.Equal(Pay, FlowPeriods.PayIn(context));
        Assert.Equal(FlowPeriod.FourWeeks, FlowPeriods.OpensOn(new Chosen().With(ProsperaSettings.FlowOpens, "28-days"), context).Period);
        context.Request.Headers.Cookie = "prospera.flow-period=28-days";
        Assert.Equal("", FlowPeriods.PayIn(context));

        Assert.Equal(new FlowTime("", Pay), FlowTime.Read(null, null, null, null, FlowPeriods.All[0], Pay));
        Assert.Equal(new FlowTime("28-days"), FlowTime.Read("28-days", null, null, null, FlowPeriods.All[0], Pay));
        Assert.Equal(new FlowTime("month", Date: Today), FlowTime.Read(null, null, "2026-12-29", null, FlowPeriods.All[0], Pay));
    }

    [Theory]
    [InlineData("month", "", "2027-01-05", "2026-12-20", true)] // January has nothing yet
    [InlineData("month", "", "2027-01-05", "2027-01-01", false)]
    [InlineData("5-weeks", "", "2027-01-05", "2026-12-20", false)]
    [InlineData("28-days", "", "2027-01-05", "2026-12-09", false)]
    [InlineData("28-days", "", "2027-01-05", "2026-12-08", true)]
    [InlineData("to-date", "", "2027-03-01", "2027-02-02", false)] // the shortest month
    [InlineData("5-weeks", Pay, "2027-01-05", "2027-01-04", true)]
    public void An_accounts_link_goes_to_a_time_with_its_latest_transaction_in_it(string opensOn, string pay, string today, string latest, bool dated)
    {
        var day = DateOnly.Parse(latest, null);
        Assert.Equal(dated ? new FlowTime(Date: day) : new(), FlowTime.With(day, DateOnly.Parse(today, null), FlowPeriods.Find(opensOn)!, pay));
    }

    /// <summary>A week on, the time that ended today still does.</summary>
    [Fact]
    public void The_switcher_comes_back_to_a_time_that_isnt_over_without_its_dates()
    {
        var flow = new GetFlowResponse { Period = FlowPeriod.MonthToDate, From = new DateOnly(2027, 2, 1).ToProto(), To = new DateOnly(2027, 2, 28).ToProto(), Ongoing = true, DayOfMonth = 31 };
        Assert.Equal(new FlowTime("to-date"), FlowTime.ToComeBackTo(flow, "", ""));
        flow.Period = FlowPeriod.Month;
        Assert.Equal(new FlowTime("month"), FlowTime.ToComeBackTo(flow, "", Pay));
        // A pay that is asked for, though none had arrived. The one kept is left to the page, which knows if it has ended by then.
        Assert.Equal(new FlowTime("", Pay), FlowTime.ToComeBackTo(flow, Pay, ""));
        Assert.Equal(new FlowTime(), FlowTime.ToComeBackTo(flow, Pay, Pay));
        // One that has ended was only looked at: what is come back to is what the page opens on.
        flow.Pays.Add(new FlowPay { ItemId = Pay, Name = "Old job", Past = true });
        Assert.Equal(new FlowTime(), FlowTime.ToComeBackTo(flow, Pay, ""));
        Assert.Equal(new FlowTime("month"), FlowTime.ToComeBackTo(flow, "", ""));
        flow.Ongoing = false;
        Assert.Null(FlowTime.ToComeBackTo(flow, "", ""));
    }

    private static (DateOnly, DateOnly) Days(FlowDates dates) => (dates.From, dates.To);
}
