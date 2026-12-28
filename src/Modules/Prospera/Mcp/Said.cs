using System.Globalization;
using System.Text;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;
using Date = Google.Type.Date;

namespace Prospera.Server.Mcp;

/// <summary>An amount as text and as whole cents.</summary>
internal sealed record Money(string Text, long Cents);

/// <summary>How a tool says and reads things: plain text, with no sentence of the API's in it.</summary>
internal static class Said
{
    public const int NameMax = 100;
    public const string EstimateNote =
        "An estimate, worked out from the assumptions given and the plans entered in Prospera. It is not advice. "
        + "It leaves out what employers and salary sacrifice put into super, and all tax: refunds, bills, and what a rental, interest or dividends do to tax. "
        + "So super, and with it net worth, is lower or different here from what Prospera's own pages show.";

    /// <summary><c>-$1,234.50</c>, with an ordinary minus sign.</summary>
    public static Money Money(long cents) => new(MoneyText.Format(cents).Replace('\u2212', '-'), cents);

    public static string Day(Date date) => DayText.ForInput(date.ToDay());

    public static string? DayOrNone(Date? date) => date is null ? null : Day(date);

    /// <summary>Hundredths of a percent as <c>6.25%</c>.</summary>
    public static string Percent(int basisPoints) => string.Create(CultureInfo.InvariantCulture, $"{basisPoints / 100m:0.##}%");

    /// <summary>
    /// A name as it goes out: whatever was typed, on one line, without characters that can't be seen, and at most
    /// <see cref="NameMax"/> long.
    /// </summary>
    public static string Name(string name)
    {
        var text = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            // Formatting characters turn text around or hide it.
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (text.Length + rune.Utf16SequenceLength > NameMax) break;
            text.Append(rune);
        }

        return text.ToString();
    }

    public static string Kind(AccountKind kind) => AccountText.Name(kind).ToLowerInvariant();

    public static string Kind(RecurringKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>An enum's own name as words: <c>loan not cleared</c>.</summary>
    public static string Words(Enum value)
    {
        var text = new StringBuilder();
        foreach (var letter in value.ToString())
        {
            if (char.IsUpper(letter) && text.Length > 0) text.Append(' ');
            text.Append(char.ToLowerInvariant(letter));
        }

        return text.ToString();
    }

    // Reading what was asked for.

    public static DateOnly ReadDay(string argument, string value) =>
        DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year >= Fields.EarliestYear
            ? day : throw new AssistantRefusal($"{argument}: give a real date as YYYY-MM-DD.");

    /// <summary>Two dates at most 12 months apart, noted for the record.</summary>
    public static (Date From, Date To) ReadPeriod(AssistantNote note, string from, string to)
    {
        var (first, last) = (ReadDay("from", from), ReadDay("to", to));
        (note.From, note.To) = (first, last);
        if (last < first) throw new AssistantRefusal("to: this is before from.");
        if (first.Year < 9998 && last >= first.AddMonths(12)) throw new AssistantRefusal("to: ask about at most 12 months at a time.");
        return (first.ToProto(), last.ToProto());
    }

    /// <summary>
    /// A month that is over, as its first and last day. Nothing finer: a day's total is often one purchase, and asking about
    /// two stretches that end a day apart comes to the same.
    /// </summary>
    public static (DateOnly First, DateOnly Last) ReadMonth(string argument, string value, DateOnly today)
    {
        if (!DateOnly.TryParseExact(value.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) || first.Year is < Fields.EarliestYear or > 9998)
            throw new AssistantRefusal($"{argument}: give a month as YYYY-MM.");
        var last = first.AddMonths(1).AddDays(-1);
        return last < today ? (first, last) : throw new AssistantRefusal($"{argument}: that month isn't over yet. Only whole months that are over can be asked about.");
    }

    /// <summary>An id of the API's; anything else never becomes part of an address.</summary>
    public static string ReadId(string argument, string value) =>
        Guid.TryParse(value, out var id) ? id.ToString() : throw new AssistantRefusal($"{argument}: this is not an id. Take ids from the other tools.");

    /// <summary>How many years ahead, of those the home offers; ten, or the nearest to it, when nothing is said.</summary>
    public static int ReadYears(int? years, IReadOnlyList<int> offered) => years is not { } asked ? offered.MinBy(y => Math.Abs(y - UsualYears))
        : offered.Contains(asked) ? asked : throw new AssistantRefusal($"years: choose {Horizons.Words(offered)}.");

    public const int UsualYears = 10;
}
