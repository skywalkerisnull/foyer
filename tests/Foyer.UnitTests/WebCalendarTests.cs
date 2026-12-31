using System.Diagnostics;
using Foyer.Host.Calendar;
using Foyer.Host.Data;

namespace Foyer.UnitTests;

/// <summary>Calendars as schools, clubs, Google and Outlook write them, and some nobody should.</summary>
public sealed class WebCalendarTests
{
    private static readonly DateTimeOffset From = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), To = From.AddDays(90);
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    private static string Event(string lines, string id = "1") => $"BEGIN:VEVENT\nUID:{id}\nDTSTAMP:20260101T000000Z\n{lines}\nEND:VEVENT\n";
    private static string File(string body) => $"BEGIN:VCALENDAR\nVERSION:2.0\nPRODID:-//x//EN\n{body}END:VCALENDAR\n".Replace("\n", "\r\n", StringComparison.Ordinal);
    private static WebCalendarText.Found? Read(string body, bool full = true, int most = 4200) => WebCalendarText.Read(File(body), Guid.NewGuid(), full, From, To, Brisbane, most);
    private static string Say(CalendarEventEntity e) => $"{e.StartsAt:MM-dd HH:mm}/{e.EndsAt:MM-dd HH:mm}{(e.AllDay ? " all day" : "")} {e.Title ?? "busy"}";
    private static string[] Said(string body, bool full = true) => [.. Read(body, full)!.Events.Select(Say)];

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20261222", "12-22 00:00/12-23 00:00 all day X")]
    [InlineData("DTSTART;VALUE=DATE:20261222\nDTEND;VALUE=DATE:20261224", "12-22 00:00/12-24 00:00 all day X")]
    [InlineData("DTSTART;TZID=Australia/Brisbane:20261222T000000\nDTEND;TZID=Australia/Brisbane:20261223T000000", "12-22 00:00/12-23 00:00 all day X")]
    [InlineData("DTSTART:20261222T090000Z\nDURATION:PT45M", "12-22 09:00/12-22 09:45 X")]
    [InlineData("DTSTART:20261222T090000Z", "12-22 09:00/12-22 09:00 X")]
    // No zone: the home's clock.
    [InlineData("DTSTART:20261222T090000\nDTEND:20261222T100000", "12-21 23:00/12-22 00:00 X")]
    [InlineData("DTSTART;TZID=Australia/Sydney:20261222T090000\nDTEND;TZID=Australia/Sydney:20261222T100000", "12-21 22:00/12-21 23:00 X")]
    [InlineData("DTSTART;TZID=E. Australia Standard Time:20261222T090000\nDTEND;TZID=E. Australia Standard Time:20261222T100000", "12-21 23:00/12-22 00:00 X")]
    [InlineData("DTSTART;TZID=\"AUS Eastern Standard Time\":20261222T090000\nDTEND;TZID=\"AUS Eastern Standard Time\":20261222T100000", "12-21 22:00/12-21 23:00 X")]
    [InlineData("DTSTART;TZID=/example.org/20070129_1/Europe/Berlin:20261222T090000\nDTEND;TZID=/example.org/20070129_1/Europe/Berlin:20261222T100000", "12-22 08:00/12-22 09:00 X")]
    // One nobody knows, with nothing said of it, is taken as the home's.
    [InlineData("DTSTART;TZID=Our Time:20261222T090000\nDTEND;TZID=Our Time:20261222T100000", "12-21 23:00/12-22 00:00 X")]
    // Begun before, and still on.
    [InlineData("DTSTART;VALUE=DATE:20261201\nDTEND;VALUE=DATE:20270201", "12-01 00:00/02-01 00:00 all day X")]
    public void Each_way_of_saying_when_is_understood(string when, string on) => Assert.Equal([on], Said(Event(when + "\nSUMMARY:X")));

    [Fact]
    public void A_time_zone_of_its_own_goes_by_its_rules_and_the_calendars_by_what_it_says()
    {
        const string rules = "BEGIN:VTIMEZONE\nTZID:Custom\nBEGIN:STANDARD\nDTSTART:16010401T030000\nRRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=4\nTZOFFSETFROM:+1100\nTZOFFSETTO:+1000\nEND:STANDARD\n"
            + "BEGIN:DAYLIGHT\nDTSTART:16011007T020000\nRRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=10\nTZOFFSETFROM:+1000\nTZOFFSETTO:+1100\nEND:DAYLIGHT\nEND:VTIMEZONE\n";
        Assert.Equal(["12-21 22:00/12-21 23:00 X"], Said(rules + Event("DTSTART;TZID=Custom:20261222T090000\nDTEND;TZID=Custom:20261222T100000\nSUMMARY:X")));
        Assert.Equal(["12-22 01:00/12-22 02:00 X"], Said("X-WR-TIMEZONE:Australia/Perth\n" + Event("DTSTART:20261222T090000\nDTEND:20261222T100000\nSUMMARY:X")));
    }

    [Fact]
    public void What_repeats_is_there_each_time_but_those_called_off_and_as_changed()
    {
        var swim = Event("DTSTART;TZID=Australia/Sydney:20200101T090000\nDTEND;TZID=Australia/Sydney:20200101T100000\nRRULE:FREQ=WEEKLY;UNTIL=20270119T000000Z\nEXDATE;TZID=Australia/Sydney:20261230T090000\nSUMMARY:Swim");
        var other = Event("DTSTART:20261225T000000Z\nSUMMARY:Lunch", "2");
        var moved = Event("RECURRENCE-ID;TZID=Australia/Sydney:20270106T090000\nDTSTART;TZID=Australia/Sydney:20270107T110000\nDTEND;TZID=Australia/Sydney:20270107T120000\nSUMMARY:Swim\\, moved");
        var off = Event("RECURRENCE-ID;TZID=Australia/Sydney:20270113T090000\nDTSTART;TZID=Australia/Sydney:20270113T090000\nSTATUS:CANCELLED\nSUMMARY:Swim");
        // The changes to it can be anywhere in the file.
        Assert.Equal(["12-22 22:00/12-22 23:00 Swim", "01-07 00:00/01-07 01:00 Swim, moved", "12-25 00:00/12-25 00:00 Lunch"], Said(swim + other + moved + off));
    }

    [Fact]
    public void What_is_private_or_not_shared_says_only_that_they_are_busy()
    {
        var body = Event("DTSTART:20261222T010000Z\nSUMMARY:Oncology\nLOCATION:Ward 3\nCLASS:PRIVATE") + Event("DTSTART:20261222T020000Z\nSUMMARY:Pay talk\nCLASS:CONFIDENTIAL", "2")
            + Event("DTSTART:20261222T030000Z\nSUMMARY:Fair\nLOCATION:Hall", "3") + Event("DTSTART;VALUE=DATE:20261223\nSUMMARY:Sam's birthday\nTRANSP:TRANSPARENT", "4");
        var full = Read(body)!.Events;
        Assert.Equal(["busy", "busy", "Fair", "Sam's birthday"], full.Select(e => e.Title ?? "busy"));
        Assert.Equal([null, null, "Hall", null], full.Select(e => e.Place));
        var busy = Read(body, full: false)!.Events;
        Assert.Equal(3, busy.Count);
        Assert.All(busy, e => Assert.Null(e.Title ?? e.Place));
    }

    [Fact]
    public void One_that_is_wrong_is_left_out_and_the_rest_are_read()
    {
        var watch = Stopwatch.StartNew();
        var found = Read("X-WR-CALNAME:Our School\\, P&C\n"
            + Event("DTSTART:20261222T090000Z\nRRULE:FREQ=SOMETIMES\nSUMMARY:No such rule", "1") + Event("SUMMARY:No time", "2")
            + Event("DTSTART:20000101T090000Z\nRRULE:FREQ=SECONDLY\nSUMMARY:Every second", "3") + Event("DTSTART:20200101T090000Z\nRRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=30\nSUMMARY:Never", "4")
            + Event($"DTSTART:19700101T090000Z\nRRULE:FREQ=DAILY;BYMINUTE={string.Join(',', Enumerable.Range(0, 60))};BYSECOND={string.Join(',', Enumerable.Range(0, 60))}\nSUMMARY:All the time", "5")
            + Event("DTSTART:20261222T090000Z\nSUMMARY:A long name that\n  goes on", "6"))!;
        Assert.Equal(["12-22 09:00/12-22 09:00 A long name that goes on"], found.Events.Select(Say));
        Assert.Equal(("Our School, P&C", 5), (found.Name, found.Unread));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"It took {watch.Elapsed}.");
    }

    [Fact]
    public void Too_much_is_refused_and_half_a_calendar_or_a_web_page_is_not_one()
    {
        Assert.Null(Read(string.Concat(Enumerable.Range(0, 4201).Select(i => Event("DTSTART:20261222T090000Z\nSUMMARY:X", i.ToString())))));
        var whole = File(Event("DTSTART:20261222T090000Z\nSUMMARY:X"));
        Assert.True(WebCalendarText.IsCalendar("\uFEFF" + whole));
        Assert.All(["", "{}", "<!DOCTYPE html><html></html>", whole[..^20]], t => Assert.False(WebCalendarText.IsCalendar(t)));
        Assert.Empty(Read("")!.Events);
    }

    [Theory]
    [InlineData("webcal://example.com/a.ics?x=1", "https://example.com/a.ics?x=1")]
    [InlineData(" http://example.com/a.ics ", "https://example.com/a.ics")]
    [InlineData("https://example.com:8443/a", "https://example.com:8443/a")]
    [InlineData("example.com/a.ics", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("ftp://example.com/a.ics", null)]
    [InlineData("https://me:secret@example.com/a.ics", null)]
    [InlineData("", null)]
    public void Only_a_web_address_is_one(string typed, string? address) => Assert.Equal(address, WebCalendars.AddressOf(typed)?.AbsoluteUri);

    /// <summary>Files made to keep a processor busy: the time taken must grow with the size, and not with its square.</summary>
    [Theory]
    [InlineData("BEGIN:VEVENT\n", 300_000)]
    [InlineData("BEGIN:VTIMEZONE\n", 260_000)]
    [InlineData("BEGIN:VEVENT\nEND:VEVEN\n", 180_000)]
    [InlineData("DTSTART;TZID=A;TZID=B", 200_000)]
    public void One_made_to_take_for_ever_doesnt(string again, int times)
    {
        var watch = Stopwatch.StartNew();
        Read(string.Concat(Enumerable.Repeat(again, times)) + "\n");
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void One_left_open_takes_nothing_after_it_away()
    {
        Assert.Equal(["12-22 09:00/12-22 09:00 X"], Said(Event("DTSTART:20261222T090000Z\nSUMMARY:X") + "BEGIN:VEVENT\nUID:2\n"));
    }
}
