using System.Globalization;
using System.Text.RegularExpressions;
using Tablinum.Contracts.Things.V1;
using Tablinum.Contracts.Upkeep.V1;

namespace Tablinum.Web;

/// <summary>How dates, money and the rest are said on a page, in a notification and to search.</summary>
public static partial class Text
{
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    public static DateOnly? Date(string? iso) => DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>"today", "tomorrow", "27 March", and with its year when that isn't plain: "14 March 2028".</summary>
    public static string Day(DateOnly date, DateOnly today) => (date.DayNumber - today.DayNumber) switch
    {
        0 => "today",
        1 => "tomorrow",
        -1 => "yesterday",
        > -330 and < 330 => date.ToString("d MMMM", Here),
        _ => date.ToString("d MMMM yyyy", Here),
    };

    public static string Day(string iso, DateOnly today) => Date(iso) is { } d ? Day(d, today) : "";

    /// <summary>"4 January", however near it is, for words that have to stay the same from one day to the next.</summary>
    public static string PlainDay(string iso) => Date(iso) is { } d ? d.ToString("d MMMM", Here) : "";

    /// <summary>A date in the past or far ahead that's always worth its year: a warranty, a receipt.</summary>
    public static string Full(string iso) => Date(iso) is { } d ? d.ToString("d MMMM yyyy", Here) : "";

    public static string Often(Schedule? s) => s?.WhenCase switch
    {
        Schedule.WhenOneofCase.Every when s.Every.Unit == Unit.Weeks => s.Every.Count == 1 ? "Every week" : $"Every {s.Every.Count} weeks",
        Schedule.WhenOneofCase.Every when s.Every.Count % 12 == 0 => s.Every.Count == 12 ? "Every year" : $"Every {s.Every.Count / 12} years",
        Schedule.WhenOneofCase.Every => s.Every.Count == 1 ? "Every month" : $"Every {s.Every.Count} months",
        Schedule.WhenOneofCase.Yearly => $"Every {s.Yearly.Day} {Here.DateTimeFormat.GetMonthName(s.Yearly.Month)}",
        Schedule.WhenOneofCase.Once => "Just once",
        Schedule.WhenOneofCase.WhenNeeded => "Only when it's needed",
        _ => "",
    };

    /// <summary>"Due today", "Was due 20 December", "Due 10 January".</summary>
    public static string Due(string iso, DateOnly today) => Date(iso) is { } d && d < today ? $"Was due {Day(d, today)}" : $"Due {Day(iso, today)}";

    /// <summary>What a job is for, in a few words: "Smoke alarms, Hallway", "Hallway", "The whole house".</summary>
    public static string For(string? thing, string? place) => (string.IsNullOrEmpty(thing), string.IsNullOrEmpty(place)) switch { (true, true) => WholeHouse, (true, _) => place!, (_, true) => thing!, _ => $"{thing}, {place}" };
    public const string WholeHouse = "The whole house";

    /// <summary>The same. A thing's own place isn't said: it's known by its name.</summary>
    public static string For(Job j) => For(j.ThingName, j.RoomId.Length > 0 || j.ThingId.Length == 0 ? j.Place : "");
    public static string For(Work w) => For(w.ThingName, w.Place);

    /// <summary>"9 am to 11 am", "from 9 am", or nothing when it isn't known.</summary>
    public static string Times(TimeOnly? from, TimeOnly? until) => from is not { } start ? "" : until is { } end ? $"{Clock(start)} to {Clock(end)}" : $"from {Clock(start)}";
    public static string Clock(TimeOnly at) => at.ToString(at.Minute == 0 ? Wording.Hour : Wording.Time, Here).ToLowerInvariant();
    public static string Times(Booking b) => Times(Time(b.From), Time(b.Until));
    public static TimeOnly? Time(string? said) => TimeOnly.TryParseExact(said, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>The day a job is on: booked, it's only on that day. Null for one that's over, or waits to be wanted.</summary>
    public static DateOnly? On(Job j) => Date(j.Booking?.On ?? j.NextDue);

    /// <summary>"Booked for tomorrow, 9 am to 11 am", "Was booked for 3 March", "Due 10 January", "Only when it's needed".</summary>
    public static string When(Job j, DateOnly today) =>
        j.Booking is { } b ? $"{(Date(b.On) < today ? "Was booked" : "Booked")} for {Day(b.On, today)}{(Times(b) is { Length: > 0 } times ? $", {times}" : "")}" : j.IsOver ? "Done" : j.NextDue.Length == 0 ? Often(j.Schedule) : Due(j.NextDue, today);

    public static string LastDone(string iso, DateOnly today) => iso.Length == 0 ? "Not done yet" : $"Last done {Day(iso, today)}";

    public static string Minutes(int minutes) => minutes switch { 0 => "", < 60 => $"about {minutes} minute{(minutes == 1 ? "" : "s")}", _ when minutes % 60 == 0 => $"about {minutes / 60} hour{(minutes == 60 ? "" : "s")}", _ => $"about {minutes / 60} h {minutes % 60} min" };

    public static string Money(int cents) => Wording.Currency + (cents / 100m).ToString(cents % 100 == 0 ? "#,0" : "#,0.00", CultureInfo.InvariantCulture);

    /// <summary>What someone typed as an amount, in cents: "240", "$1,149.00". Null when it isn't one: some write "38,50", and that isn't $3,850.</summary>
    public static int? Cents(string? typed) => string.IsNullOrWhiteSpace(typed) ? 0
        : Amount().IsMatch(typed.Trim()) && decimal.TryParse(typed.Trim().TrimStart('$', '£', '€', ' '), NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d) && d is >= 0 and <= 1_000_000 && decimal.Round(d, 2) == d ? (int)(d * 100) : null;

    public const string NoCost = "Enter dollars, with a point before any cents: 240, 38.50 or 1,149.";

    // Commas only where they set off thousands.
    [GeneratedRegex(@"^[$£€]?\s*((\d{1,3}(,\d{3})+|\d+)(\.\d*)?|\.\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Amount();

    public static string Size(int bytes) => bytes >= 1024 * 1024 ? (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB" : $"{Math.Max(1, bytes / 1024)} KB";

    /// <summary>A name that's one of ours put in a sentence: only its first letter changes, and not in "HEPA filter".</summary>
    public static string InSentence(string name) => name.Length > 1 && char.IsUpper(name[0]) && char.IsLower(name[1]) ? char.ToLower(name[0], Here) + name[1..] : name;

    public static string Of(PaperKind kind) => kind switch { PaperKind.Manual => "Manual", PaperKind.Receipt => "Receipt", PaperKind.Warranty => "Warranty", PaperKind.Photo => "Photo", _ => "Other" };
    public static string Of(ThingKind kind) => kind switch { ThingKind.Appliance => "Appliance", ThingKind.Building => "Part of the house", ThingKind.Outdoors => "Outdoors", ThingKind.Tool => "Tool", ThingKind.Furniture => "Furniture", ThingKind.Vehicle => "Vehicle", _ => "Something else" };
    public static string TypeOf(Paper p) => $"{(p.ContentType.EndsWith("pdf", StringComparison.Ordinal) ? "PDF" : "Photo")}, {Size(p.SizeBytes)}";

    /// <summary>A consumable with its size: "Water filter, WF-200".</summary>
    public static string Sized(string name, string size) => size.Length == 0 ? name : $"{name}, {size}";

    /// <summary>"2 × AA battery".</summary>
    public static string Battery(Room r) => r.BatteryCount == 0 ? "" : r.BatteryId.Length == 0 ? $"{r.BatteryCount} batter{(r.BatteryCount == 1 ? "y" : "ies")}" : $"{r.BatteryCount} × {Sized(r.BatteryName, r.BatterySize)}";
    /// <summary>"8 months", "2 years", "3 weeks": near enough to say how long a battery lasted.</summary>
    public static string Lasted(int days) => days switch { 1 => "1 day", < 21 => $"{days} days", < 75 => $"{(days + 3) / 7} weeks", < 700 => $"{(days + 15) / 30} months", _ => $"{(days / 365.25).ToString("0.#", CultureInfo.InvariantCulture)} years" };
    public static string Of(RoomCheck c) => c.Result switch { RoomResult.Fine => "Fine", RoomResult.BatteryChanged => "Battery changed", RoomResult.NeedsSomething => $"Needs: {InSentence(c.Note)}", _ => "" };
    /// <summary>What a round left, in words: "Not looked at: Hallway, Study". Nothing when it was all of them, or wasn't a round.</summary>
    public static string Left(Work w) => w.RoomsLeft.Count == 0 ? "" : $"Not looked at: {string.Join(", ", w.RoomsLeft)}";

    public static string WhoDid(Work w) => w.TradeName.Length > 0 ? w.TradeName : w.PersonName;
    /// <summary>"24 September, Alex, $240".</summary>
    public static string About(Work w, DateOnly today) => Capital(string.Join(", ", ((string[])[Day(w.DoneOn, today), WhoDid(w), w.CostCents > 0 ? Money(w.CostCents) : ""]).Where(s => s.Length > 0)));

    public static string Capital(string words) => words.Length == 0 ? words : char.ToUpper(words[0], Here) + words[1..];
}
