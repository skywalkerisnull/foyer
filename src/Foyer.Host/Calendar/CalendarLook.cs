using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Parts;

namespace Foyer.Host.Calendar;

public enum CalendarViews { Month, Week, List }

/// <summary>An entry with its place, and the colour of whose it is.</summary>
public sealed record Shown(CalendarEntry Entry, Placed At, ModuleInfo? Part, string Colours);

/// <summary>One page of the calendar: what's on, by whose clock, and where its links go.</summary>
/// <param name="First">The month's 1st, the week's first day, or the list's.</param>
/// <param name="Day">The one chosen.</param>
/// <param name="Now">By the same clock.</param>
/// <param name="WholeDay">All the hours of a week, not only those with something on.</param>
public sealed record CalendarLook(CalendarViews View, DateOnly First, DateOnly Day, DateTime Now, DayOfWeek Starts, bool WholeDay, TimeZoneInfo Zone, IReadOnlyList<Shown> On)
{
    public const string Cookie = "foyer.calendar";
    public static readonly CultureInfo Words = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>Days that may have more on than was read: a part didn't answer, or a calendar's copy doesn't reach them.</summary>
    public IReadOnlySet<DateOnly> Unsure { get; init; } = new HashSet<DateOnly>();

    /// <summary>The bins, a day's apart from what's on: they're drawn beside the date and take no line from it.</summary>
    public IReadOnlyList<Shown> Bins { get; init; } = [];
    public IReadOnlyList<Shown> BinsOn(DateOnly day) => [.. Bins.Where(s => s.At.First == day)];
    /// <summary>"Bins collected: red and green, out Sunday night".</summary>
    public static string SayBins(Shown one) => one.Entry.Detail.Length > 0 ? $"{one.Entry.Title}: {one.Entry.Detail}" : one.Entry.Title;

    /// <summary>What whoever is looking can add on a day (<see cref="ModuleInfo.OnADay"/>).</summary>
    public IReadOnlyList<DayAdd> Adds { get; init; } = [];

    /// <summary>How many the list goes over, which is a setting.</summary>
    public int Listed { get; init; } = 7;
    private int Days => View == CalendarViews.List ? Listed : 7;

    public DateOnly Today => DateOnly.FromDateTime(Now);

    public static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateOnly? Read(string? day, DateOnly today) =>
        DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var said) && Math.Abs(said.DayNumber - today.DayNumber) < 3660 ? said : null;
    public static CalendarViews? ViewOf(string? said) => said switch { "month" => CalendarViews.Month, "week" => CalendarViews.Week, "list" => CalendarViews.List, _ => null };
    public static string NameOf(CalendarViews view) => view switch { CalendarViews.Month => "month", CalendarViews.Week => "week", _ => "list" };

    /// <summary>The first and last day a page shows.</summary>
    public static (DateOnly First, DateOnly Last) DaysOf(CalendarViews view, DateOnly first, DayOfWeek starts, int listed = 7) => view switch
    {
        CalendarViews.Month when CalendarGrid.Weeks(first, starts) is var weeks => (weeks[0], weeks[^1].AddDays(6)),
        CalendarViews.List => (first, first.AddDays(listed - 1)),
        _ => (first, first.AddDays(6)),
    };

    /// <summary>Where a page of a view begins, for it to have a day in it.</summary>
    public static DateOnly FirstOf(CalendarViews view, DateOnly day, DayOfWeek starts) => view switch
    {
        CalendarViews.Month => new(day.Year, day.Month, 1),
        CalendarViews.Week => IWeeks.StartOf(day, starts),
        _ => day,
    };

    public static Shown Place(CalendarEntry e, int id, TimeZoneInfo zone, ModuleInfo? part, int colour)
    {
        DateTime? Local(Google.Protobuf.WellKnownTypes.Timestamp? at) => at is null ? null : TimeZoneInfo.ConvertTime(at.ToDateTimeOffset(), zone).DateTime;
        var lasts = e.StartTime is { } from && e.EndTime is { } to ? to.ToDateTimeOffset() - from.ToDateTimeOffset() : TimeSpan.Zero;
        return new(e, new(id, Day(e.FirstDay), Day(e.LastDay), Local(e.StartTime), Local(e.EndTime), lasts), part, part is not null ? $"--k:{part.Colour};--on:var(--on-tile)" : $"--k:var(--p{colour});--on:var(--on-p)");

        static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public Shown Of(int id) => On[id];
    public IReadOnlyList<Shown> OnDay(DateOnly day) => [.. On.Where(s => s.At.First <= day && s.At.Last >= day)];

    /// <summary>The page with a day chosen, or another period.</summary>
    public string To(DateOnly first, DateOnly? day = null, bool? whole = null) =>
        $"/calendar?view={NameOf(View)}&first={Key(first)}{(day is { } chosen && View != CalendarViews.List ? "&day=" + Key(chosen) : "")}{((whole ?? WholeDay) && View == CalendarViews.Week ? "&hours=all" : "")}";

    /// <summary>Another view of the day chosen. js/foyer.js changes the day in these as another is chosen.</summary>
    public string As(CalendarViews view) => $"/calendar?view={NameOf(view)}&day={Key(Day)}";

    public string Previous => To(View == CalendarViews.Month ? First.AddMonths(-1) : First.AddDays(-Days));
    public string Next => To(View == CalendarViews.Month ? First.AddMonths(1) : First.AddDays(Days));

    /// <summary>"December 2026", "21 to 27 December 2026", "28 December 2026 to 3 January 2027".</summary>
    public string Period
    {
        get
        {
            if (View == CalendarViews.Month) return First.ToString("MMMM yyyy", Words);
            var last = First.AddDays(Days - 1);
            if (last == First) return First.ToString("d MMMM yyyy", Words);
            var from = First.Year != last.Year ? "d MMMM yyyy" : First.Month != last.Month ? "d MMMM" : "%d";
            return $"{First.ToString(from, Words)} to {last.ToString("d MMMM yyyy", Words)}";
        }
    }

    /// <summary>"Friday 18 December", after "Today" when it is.</summary>
    public string Say(DateOnly day) => (day == Today ? "Today, " : day == Today.AddDays(1) ? "Tomorrow, " : "") + Long(day);
    private static string Long(DateOnly day) => day.ToString("dddd d MMMM", Words);

    /// <summary>A day's link in words: colour and shape are never the only sign.</summary>
    public string Sums(DateOnly day, int count)
    {
        var read = CalendarReader.Covers(day, Today);
        var on = count switch { 0 => !read || BinsOn(day).Count > 0 ? "" : Unsure.Contains(day) ? "nothing on that could be read" : "nothing on", 1 => "1 thing on", _ => $"{count} things on" };
        return string.Join(", ", new[] { Say(day), on, string.Join(", ", BinsOn(day).Select(SayBins)), read ? "" : "appointments not read" }.Where(s => s.Length > 0));
    }

    /// <summary>What a day with nothing on says. It's only free when everything was read.</summary>
    public string Nothing(DateOnly day) => !CalendarReader.Covers(day, Today) ? "Appointments aren't read this far away." : Unsure.Contains(day) ? "Nothing on that could be read." : "Nothing on.";

    /// <summary>A line's time on a grid: when it begins, if it has one.</summary>
    public static string Begins(Shown one) => one.At.IsAllDay ? "" : Short(one.At.Starts!.Value);

    public static string Name(CalendarEntry e) => e.Title.Length > 0 ? e.Title : "Busy";
    public static string Whose(CalendarEntry e) => e.CalendarName.Length > 0 ? e.CalendarName : e.PersonName;

    /// <summary>"6 pm" or "6:30 pm", for a line on a grid.</summary>
    public static string Short(DateTime at) => at.ToString(at.Minute == 0 ? Wording.Hour : Wording.Time, Words);
    private static string Clock(DateTime at) => at.ToString(Wording.Time, Words);

    /// <summary>As it is on one day, when it goes over several.</summary>
    public static string When(Shown one, DateOnly day)
    {
        if (one.At.Starts is not { } from) return one.Entry.Part.Length > 0 ? "" : "All day";
        if (one.At.IsAllDay) return "All day";
        if (one.At.Ends is not { } to) return Clock(from);
        return (one.At.First == day, one.At.Last == day) switch
        {
            (true, true) => from == to ? Clock(from) : $"{Clock(from)} to {Clock(to)}",
            (true, false) => "From " + Clock(from),
            (false, true) => "Until " + Clock(to),
            _ => "All day",
        };
    }

    /// <summary>All of when it's on, with its days.</summary>
    public static string Whole(Shown one)
    {
        var at = one.At;
        if (at.First == at.Last) return string.Join(", ", new[] { Long(at.First), When(one, at.First) }.Where(s => s.Length > 0));
        return !at.IsAllDay && at.Starts is { } from && at.Ends is { } to ? $"{Long(at.First)}, {Clock(from)} to {Long(DateOnly.FromDateTime(to))}, {Clock(to)}" : $"{Long(at.First)} to {Long(at.Last)}";
    }
}
