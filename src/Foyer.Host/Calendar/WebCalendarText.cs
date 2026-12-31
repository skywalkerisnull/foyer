using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;

namespace Foyer.Host.Calendar;

/// <summary>
/// Reads an iCalendar file somebody else wrote. Each event, with the changes to single times of it, is read on its own: one that's wrong is left out and
/// the rest are kept, and none can take for ever.
/// </summary>
internal static partial class WebCalendarText
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);

    /// <param name="Name">What it calls itself.</param>
    /// <param name="Unread">How many events couldn't be read.</param>
    public sealed record Found(string? Name, IReadOnlyList<CalendarEventEntity> Events, int Unread);

    /// <summary>Whether it's a calendar, and all of one: half a file would look like the rest had been called off.</summary>
    public static bool IsCalendar(string text)
    {
        var trimmed = text.AsSpan().Trim("\uFEFF \t\r\n");
        return trimmed.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith("END:VCALENDAR", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What's on between two moments, holding only what's shared. Null when there's too much in it.</summary>
    /// <param name="home">Whose clock a time goes by when it doesn't say, nor the calendar.</param>
    /// <param name="most">Events. More than <see cref="ServerSettings.WebCalendarEvents"/> isn't a family's calendar.</param>
    public static Found? Read(string text, Guid calendar, bool full, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo home, int most)
    {
        var watch = Stopwatch.StartNew();
        // A long line goes on in the next, which starts with a space.
        text = Folded().Replace(text, "");
        var own = Zone(Header(text, "X-WR-TIMEZONE")) ?? home;
        if (Zones(text, own, watch) is not { } zones) return null;
        text = TimeZoneIds().Replace(text, m => m.Groups[1].Value + (zones.GetValueOrDefault(m.Groups[2].Value.Trim('"')) ?? own.Id));
        var (events, unread) = (new List<CalendarEventEntity>(), 0);
        // The same event's pieces, wherever they are in the file. One without an id is on its own.
        var alone = 0;
        foreach (var one in Blocks(text, "VEVENT").GroupBy(e => Header(e, "UID") ?? $"\n{alone++}"))
        {
            if (watch.Elapsed > Longest) return null;
            try
            {
                foreach (var found in Of(string.Concat(one), from, to, own, calendar, full, most))
                {
                    if (events.Count >= most) return null;
                    events.Add(found);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                unread++;
            }
        }

        return new(Header(text, "X-WR-CALNAME") is { } name ? Plain(name) : null, events, unread);
    }

    private static List<CalendarEventEntity> Of(string pieces, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo own, Guid calendar, bool full, int most)
    {
        var read = Ical.Net.Calendar.Load($"BEGIN:VCALENDAR\r\nVERSION:2.0\r\n{pieces}END:VCALENDAR\r\n") ?? throw new FormatException();
        var all = new List<CalendarEventEntity>();
        foreach (var e in read.Events)
        {
            // Nothing in a family's day comes round every minute, and working out years of it would take for ever.
            if (e.RecurrenceRule is { } rule && (rule.Frequency is Ical.Net.FrequencyType.Secondly or Ical.Net.FrequencyType.Minutely
                || Math.Max(1, rule.ByHour.Count) * Math.Max(1, rule.ByMinute.Count) * Math.Max(1, rule.BySecond.Count) > 24)) throw new FormatException();
            if (e.DtStart is not { } start || start.Year < 1900) throw new FormatException();
        }

        var first = new CalDateTime(from.UtcDateTime.AddDays(-1), "UTC");
        foreach (var on in read.GetOccurrences<CalendarEvent>(first, new EvaluationOptions { MaxUnmatchedIncrementsLimit = 1000 }))
        {
            if (on.Source is not CalendarEvent e) continue;
            var starts = on.Period.StartTime;
            var ends = on.Period.EffectiveEndTime ?? starts;
            var allDay = !starts.HasTime;
            var (start, end) = allDay ? (Midnight(starts.Value), Midnight(ends.Value)) : (Moment(starts, own), Moment(ends, own));
            // They come in order, as near as time zones allow.
            if (start > to.AddDays(2)) break;
            // Some write a whole day as from midnight to midnight.
            if (!allDay && starts.Value.TimeOfDay == TimeSpan.Zero && ends.Value.TimeOfDay == TimeSpan.Zero && ends.Value > starts.Value) (allDay, start, end) = (true, Midnight(starts.Value), Midnight(ends.Value));
            if (end < start || start >= to || end < from || string.Equals(e.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            // Marked private or confidential, or anything but public: only that they're busy.
            var open = full && (e.Class is not { Length: > 0 } kind || kind.Equals("PUBLIC", StringComparison.OrdinalIgnoreCase));
            // Something they're free for says nothing when all it can say is "busy".
            if (!open && string.Equals(e.Transparency, "TRANSPARENT", StringComparison.OrdinalIgnoreCase)) continue;
            if (all.Count >= most) throw new FormatException();
            all.Add(new()
            {
                Id = Guid.CreateVersion7(), CalendarId = calendar, StartsAt = start, EndsAt = end, AllDay = allDay,
                Title = open ? CalendarReader.Cut(e.Summary?.Trim() is { Length: > 0 } said ? said : "No title", 300) : null,
                Place = open && e.Location?.Trim() is { Length: > 0 } place ? CalendarReader.Cut(place, 300) : null,
            });
        }

        return all;
    }

    private static DateTimeOffset Midnight(DateTime day) => new(DateTime.SpecifyKind(day.Date, DateTimeKind.Unspecified), TimeSpan.Zero);

    /// <summary>A time without a zone goes by the calendar's.</summary>
    private static DateTimeOffset Moment(CalDateTime at, TimeZoneInfo own)
    {
        if (!at.IsFloating) return new(DateTime.SpecifyKind(at.AsUtc, DateTimeKind.Utc));
        var said = DateTime.SpecifyKind(at.Value, DateTimeKind.Unspecified);
        return new DateTimeOffset(said, own.GetUtcOffset(said)).ToUniversalTime();
    }

    /// <summary>
    /// Each piece of that kind that has an end, from its first line to its last. Line by line, once through: a pattern would look for the end again
    /// from every beginning, and a file of nothing but beginnings would keep a processor busy for an hour.
    /// </summary>
    private static List<string> Blocks(string text, string kind)
    {
        var (begin, end) = ("BEGIN:" + kind, "END:" + kind);
        var found = new List<string>();
        int at = 0, from = -1;
        while (at < text.Length)
        {
            var next = text.IndexOf('\n', at) + 1;
            if (next == 0) next = text.Length;
            var line = text.AsSpan(at, next - at);
            // One begun inside another belongs to it.
            if (from < 0 && line.TrimEnd("\r\n").Equals(begin, StringComparison.OrdinalIgnoreCase)) from = at;
            else if (from >= 0 && line.StartsWith(end, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(text[from..next]);
                from = -1;
            }

            at = next;
        }

        return found;
    }

    /// <summary>What to call each time zone in it that has a name of its own, by the rules the file gives for it. Null when that takes too long.</summary>
    private static Dictionary<string, string>? Zones(string text, TimeZoneInfo own, Stopwatch watch)
    {
        var rules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var said in Blocks(text, "VTIMEZONE")) if (Header(said, "TZID") is { } id) rules.TryAdd(id.Trim('"'), said);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in TimeZoneIds().Matches(text).Select(m => m.Groups[2].Value.Trim('"')).Distinct(StringComparer.Ordinal))
        {
            if (watch.Elapsed > Longest) return null;
            names[id] = (Zone(id) ?? (rules.TryGetValue(id, out var said) ? Zone(Header(said, "X-LIC-LOCATION")) ?? Like(said, own) : null) ?? own).Id;
        }

        return names;
    }

    /// <summary>"Australia/Brisbane", Windows' "E. Australia Standard Time", or a program's own way there: "/example.org/2007/Europe/Berlin".</summary>
    private static TimeZoneInfo? Zone(string? id)
    {
        if (id is not { Length: > 0 and <= 200 }) return null;
        var pieces = id.Trim('"').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var name in new[] { id, string.Join('/', pieces.TakeLast(3)), string.Join('/', pieces.TakeLast(2)), pieces.LastOrDefault() ?? "" })
        {
            // By the name everyone knows, which the reader does too.
            if (name.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone))
                return zone.HasIanaId || !TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? zone : TimeZoneInfo.FindSystemTimeZoneById(iana);
        }

        return null;
    }

    /// <summary>The home's own if it keeps the same time in January and July, or else one that does.</summary>
    private static TimeZoneInfo? Like(string rules, TimeZoneInfo own)
    {
        TimeSpan? Offset(string part) => Regex.Match(rules, $@"BEGIN:{part}\r?\n(?:(?!END:)[^\n]*\n)*?TZOFFSETTO:([+-])(\d\d)(\d\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(0.2)) is { Success: true } m
            ? (m.Groups[1].Value == "-" ? -1 : 1) * new TimeSpan(int.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].ValueSpan, CultureInfo.InvariantCulture), 0) : null;
        if (Offset("STANDARD") is not { } standard) return null;
        var summer = Offset("DAYLIGHT") ?? standard;
        var south = Regex.Match(rules, @"BEGIN:DAYLIGHT\r?\n(?:(?!END:)[^\n]*\n)*?DTSTART[^:\n]*:\d{4}(\d\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(0.2)) is { Success: true } d && int.Parse(d.Groups[1].ValueSpan, CultureInfo.InvariantCulture) >= 7;
        var (january, july) = south ? (summer, standard) : (standard, summer);
        var year = DateTime.UtcNow.Year;
        bool Same(TimeZoneInfo z) => z.GetUtcOffset(new DateTime(year, 1, 15)) == january && z.GetUtcOffset(new DateTime(year, 7, 15)) == july;
        return Same(own) ? own : TimeZoneInfo.GetSystemTimeZones().FirstOrDefault(z => z.HasIanaId && Same(z));
    }

    /// <summary>What the first line of that name says.</summary>
    private static string? Header(string text, string name)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (!line.StartsWith(name, StringComparison.OrdinalIgnoreCase) || line.Length <= name.Length || line[name.Length] is not (':' or ';')) continue;
            var said = line[(line.IndexOf(':') + 1)..].Trim();
            return said.Length > 0 ? said.ToString() : null;
        }

        return null;
    }

    private static string Plain(string text) => text.Replace("\\,", ",", StringComparison.Ordinal).Replace("\\;", ";", StringComparison.Ordinal).Replace("\\n", " ", StringComparison.OrdinalIgnoreCase).Replace("\\\\", "\\", StringComparison.Ordinal);

    [GeneratedRegex(@"\r?\n[ \t]", RegexOptions.CultureInvariant)]
    private static partial Regex Folded();

    // From the start of its line, so each line is gone through once.
    [GeneratedRegex("""^((?:DTSTART|DTEND|RECURRENCE-ID|EXDATE|RDATE)(?:;[^:;\n]*)*?;TZID=)("[^"\n]*"|[^;:"\n]+)""", RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex TimeZoneIds();
}
