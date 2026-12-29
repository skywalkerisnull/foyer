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
        _ => "",
    };

    /// <summary>"Due today", "Was due 20 December", "Due 10 January".</summary>
    public static string Due(string iso, DateOnly today) => Date(iso) is { } d && d < today ? $"Was due {Day(d, today)}" : $"Due {Day(iso, today)}";

    public static string LastDone(string iso, DateOnly today) => iso.Length == 0 ? "Not done yet" : $"Last done {Day(iso, today)}";

    public static string Minutes(int minutes) => minutes switch { 0 => "", < 60 => $"about {minutes} minute{(minutes == 1 ? "" : "s")}", _ when minutes % 60 == 0 => $"about {minutes / 60} hour{(minutes == 60 ? "" : "s")}", _ => $"about {minutes / 60} h {minutes % 60} min" };

    public static string Money(int cents) => Wording.Currency + (cents / 100m).ToString(cents % 100 == 0 ? "#,0" : "#,0.00", CultureInfo.InvariantCulture);

    /// <summary>What someone typed as an amount, in cents: "240", "$1,149.00". Null when it isn't one: some write "38,50", and that isn't $3,850.</summary>
    public static int? Cents(string? typed) => string.IsNullOrWhiteSpace(typed) ? 0
        : Amount().IsMatch(typed.Trim()) && decimal.TryParse(typed.Trim().TrimStart('$', '£', '€', ' '), NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d) && d is >= 0 and <= 1_000_000 && decimal.Round(d, 2) == d ? (int)(d * 100) : null;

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

    public static string WhoDid(Work w) => w.TradeName.Length > 0 ? w.TradeName : w.PersonName;
    /// <summary>"24 September, Alex, $240".</summary>
    public static string About(Work w, DateOnly today) => Capital(string.Join(", ", ((string[])[Day(w.DoneOn, today), WhoDid(w), w.CostCents > 0 ? Money(w.CostCents) : ""]).Where(s => s.Length > 0)));

    public static string Capital(string words) => words.Length == 0 ? words : char.ToUpper(words[0], Here) + words[1..];
}
