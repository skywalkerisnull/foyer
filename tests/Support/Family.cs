using Foyer.Contracts.Home.V1;
using Google.Protobuf.WellKnownTypes;

namespace Foyer.Tests;

/// <summary>An invented family's busy month, for pictures and for what a full calendar has to stand: three people, things over several days, some at once, and a day with eight.</summary>
public static class Family
{
    public static readonly string[] People = ["Robin", "Alex", "Kim"];

    /// <param name="Who">Which of them. Kim's is only "busy".</param>
    /// <param name="Minutes">Null for one that lasts all day.</param>
    public sealed record Event(int Who, DateOnly First, DateOnly Last, TimeOnly? At, int? Minutes, string? Title, string? Place = null, string? Calendar = null);

    /// <param name="busiest">The day with eight.</param>
    public static IReadOnlyList<Event> Events(DateOnly month, DateOnly busiest)
    {
        DateOnly D(int day) => new(month.Year, month.Month, day);
        Event All(int who, int first, int last, string title, string? place = null, string? calendar = null) => new(who, D(first), D(last), null, null, title, place, calendar);
        Event At(int who, DateOnly day, string at, int minutes, string? title, string? place = null) => new(who, day, day, TimeOnly.Parse(at), minutes, title, place);
        return
        [
            All(0, 3, 6, "Camping by the lake", "Cedar Bay"), All(1, 5, 5, "Pupil-free day", null, "Hill School"), All(1, 9, 17, "Book fair", "The library", "Hill School"), All(0, 12, 15, "Away for work"),
            At(0, D(2), "08:30", 45, "Dentist", "12 High Street"), At(1, D(2), "15:30", 60, "Swimming"), At(1, D(9), "15:30", 60, "Swimming"), At(1, D(16), "15:30", 60, "Swimming"), At(2, D(10), "09:00", 420, null), At(2, D(11), "09:00", 420, null),
            At(0, D(18), "21:30", 240, "Late flight home", "Gate 14"), At(1, D(20), "05:15", 90, "Rowing"), At(0, D(24), "18:00", 180, "Choir with a very long name that never fits on one line"),
            new(1, busiest, busiest, null, null, "Sam's birthday"), At(0, busiest, "09:00", 90, "Budget review", "Room 4"), At(1, busiest, "09:30", 60, "Parent interview", "Hill School"), At(2, busiest, "09:45", 120, null),
            At(0, busiest, "13:00", 15, "Pick up the cake"), At(1, busiest, "15:00", 180, "Party", "Home"),
        ];
    }

    /// <summary>What parts add: with the six above, eight on the busiest day.</summary>
    public static IReadOnlyList<(string Part, DatedItem Item)> Dates(DateOnly first, DateOnly last, DateOnly busiest)
    {
        string[] dinners = ["Spaghetti", "Lentil soup", "Roast vegetables", "Tacos", "Fried rice", "Pizza", "Chicken pie"];
        return
        [
            .. Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(first.AddDays).Where(d => d.Day % 7 != 4 || d == busiest).Select(d => ("mise", new DatedItem(d, new TimeOnly(18, 30), dinners[d.DayNumber % 7], "Dinner", "/mise/plan"))),
            .. Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(first.AddDays).Where(d => d.Day % 6 == 1 || d == busiest).Select(d => ("potager", new DatedItem(d, null, d.Day % 4 == 1 ? "Tie up the tomatoes" : "Feed the citrus", "Garden", "/potager"))),
        ];
    }

    /// <summary>The same as the API gives them, by a clock.</summary>
    public static IReadOnlyList<CalendarEntry> Entries(DateOnly month, DateOnly busiest, TimeZoneInfo zone)
    {
        static string Say(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        DateTimeOffset Moment(DateTime at) => new DateTimeOffset(at, zone.GetUtcOffset(at)).ToUniversalTime();
        var all = new List<(int Kind, TimeOnly At, CalendarEntry Entry)>();
        foreach (var e in Events(month, busiest))
        {
            var starts = e.At is { } at ? e.First.ToDateTime(at) : (DateTime?)null;
            var ends = starts?.AddMinutes(e.Minutes!.Value);
            all.Add((starts is null ? 0 : 1, e.At ?? default, new()
            {
                FirstDay = Say(e.First), LastDay = Say(ends is { } to ? DateOnly.FromDateTime(to.AddTicks(-1)) : e.Last), Title = e.Title ?? "", Detail = e.Place ?? "", PersonId = $"{e.Who}", PersonName = People[e.Who], CalendarName = e.Calendar ?? "",
                StartTime = starts is { } s ? Moment(s).ToTimestamp() : null, EndTime = ends is { } n ? Moment(n).ToTimestamp() : null,
            }));
        }

        foreach (var (part, d) in Dates(month.AddDays(-7), month.AddDays(45), busiest))
        {
            all.Add((d.Time is null ? 2 : 1, d.Time ?? default, new() { FirstDay = Say(d.Day), LastDay = Say(d.Day), Title = d.Title, Detail = d.Detail, Part = part, Path = d.Path, StartTime = d.Time is { } t ? Moment(d.Day.ToDateTime(t)).ToTimestamp() : null }));
        }

        return [.. all.OrderBy(a => a.Entry.FirstDay, StringComparer.Ordinal).ThenBy(a => a.Kind).ThenBy(a => a.At).Select(a => a.Entry)];
    }
}
