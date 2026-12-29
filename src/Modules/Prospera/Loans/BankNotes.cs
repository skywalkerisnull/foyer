using System.Globalization;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Forecasts;
using Prospera.Server.Transactions;

namespace Prospera.Server.Loans;

/// <summary>A row that may be a note from the bank.</summary>
internal readonly record struct NoteRow(DateOnly Date, long AmountCents, string Text);

/// <summary>A rate that a bank's row tells of.</summary>
/// <param name="From">The date in its words, or its own when they have none.</param>
/// <param name="RowDate">The row's own date.</param>
/// <param name="Confirms">It says what the rate was on that date, not that it began then.</param>
internal sealed record RateNote(DateOnly From, int RateBp, DateOnly RowDate, bool Confirms);

internal enum OffsetNoteKind
{
    /// <summary>On a loan: this account was added as its offset that day.</summary>
    Named,
    /// <summary>On an account: all of its balance counts from this night.</summary>
    Whole,
    /// <summary>On an account: only a part of its balance counts from this night.</summary>
    Partly,
    /// <summary>On an account: from this night it isn't an offset any more.</summary>
    Ended,
}

/// <summary>Something that a bank's row says of an offset.</summary>
/// <param name="On">The date in its words, or its own when they have none.</param>
/// <param name="LastFour">The end of the number of the account that a loan's row names; null for a note an account has about itself.</param>
internal sealed record OffsetNote(OffsetNoteKind Kind, DateOnly On, string? LastFour = null);

/// <summary>
/// Reads the rows of no money that a bank puts on a loan to say its rate and offsets, and on an offset account about itself. Every
/// wording that is known is here; any other row is left alone, never guessed at. Its words are a person's own records, so nothing here
/// logs them.
/// </summary>
internal static partial class BankNotes
{
    public const int MaxBp = 2500;
    /// <summary>How far the date in the words can be from the row's own. Banks tell of a change some weeks ahead, or on the day.</summary>
    public const int MaxDaysApart = 90;

    private static readonly string[] Months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];

    /// <summary>Whether the words are one of the notes that can be read here, whatever they say and whichever account they are on.</summary>
    public static bool IsNote(string text)
    {
        var words = MatchText.From(text);
        return Wording().IsMatch(words) || Named().IsMatch(words) || Arranged().IsMatch(words) || Ended().IsMatch(words);
    }

    /// <summary>Null when it isn't a note of a loan's rate, or gives a rate or date that can't be right.</summary>
    /// <param name="kind">What the row's account is. An everyday account's notes are of its overdraft.</param>
    public static RateNote? Rate(AccountKind kind, NoteRow row)
    {
        if (!kind.IsLoan() || row.AmountCents != 0) return null;
        var text = MatchText.From(row.Text);
        if (Wording().Match(text) is not { Success: true } found) return null;
        if (BasisPoints(found.Groups["whole"].Value, found.Groups["part"].Value) is not { } rate) return null;
        if (!found.Groups["day"].Success) return new(row.Date, rate, row.Date, true);
        return DayNear(found, row) is { } from ? new(from, rate, row.Date, false) : null;
    }

    /// <summary>Null when it isn't a note of an offset, or gives a date that can't be right. A loan's note about itself says nothing of another account, so it is null too.</summary>
    /// <param name="kind">What the row's account is.</param>
    public static OffsetNote? Offset(AccountKind kind, NoteRow row)
    {
        if (row.AmountCents != 0) return null;
        var text = MatchText.From(row.Text);
        if (kind.IsLoan()) return Named().Match(text) is { Success: true } named && Digits(named.Groups["number"].Value) is { Length: >= 4 } digits ? new(OffsetNoteKind.Named, row.Date, digits[^4..]) : null;
        if (!kind.HoldsCash()) return null;
        if (Arranged().Match(text) is { Success: true } arranged) return DayNear(arranged, row) is { } from ? new(decimal.Parse(arranged.Groups["part"].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) == 100 ? OffsetNoteKind.Whole : OffsetNoteKind.Partly, from) : null;
        return Ended().Match(text) is { Success: true } ended && DayNear(ended, row) is { } end ? new(OffsetNoteKind.Ended, end) : null;
    }

    private static string Digits(string number) => string.Concat(number.Where(char.IsAsciiDigit));

    [GeneratedRegex(@"^ACCOUNT #? ?(?<number>[0-9][0-9 -]*[0-9]) ADDED AS OFFSET ACCOUNT\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    [GeneratedRegex(@"^AS FROM (?<day>[0-9]{1,2}) (?<month>[A-Z]{3}) (?<year>[0-9]{4}),? ACCOUNT IS IN A (?<part>[0-9]{1,3}(?:\.[0-9]+)?) ?% OFFSET ARRANGEMENT\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex Arranged();

    [GeneratedRegex(@"^FROM (?<day>[0-9]{1,2}) (?<month>[A-Z]{3}) (?<year>[0-9]{4}),? ACCOUNT NO LONGER IN AN OFFSET ARRANGEMENT\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex Ended();

    /// <summary>
    /// "Please note from [date] your debit [interest] rate is [rate]%", a change; and without the date, a confirmation of the rate then.
    /// The words around "debit" are those the bank is known to use. Any other, such as "margin" or "default", may be of another rate than the loan is charged.
    /// </summary>
    [GeneratedRegex(@"^PLEASE NOTE (?:FROM (?<day>[0-9]{1,2}) (?<month>[A-Z]{3}) (?<year>[0-9]{4}),? )?YOUR (?:CURRENT )?DEBIT (?:INT\.?|INTEREST) RATE IS (?<whole>[0-9]{1,2})(?:\.(?<part>[0-9]{1,6}))? ?%\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex Wording();

    /// <summary>Null when it isn't in whole basis points, is nothing, or is more than a loan's rate can be.</summary>
    private static int? BasisPoints(string whole, string part)
    {
        if (part.Length > 2 && part[2..].Any(c => c != '0')) return null;
        var rate = int.Parse(whole + part.PadRight(2, '0')[..2], NumberStyles.None, CultureInfo.InvariantCulture);
        return rate is > 0 and <= MaxBp ? rate : null;
    }

    /// <summary>The date in a row's words. Null when it isn't one, or is too far from the row's own.</summary>
    private static DateOnly? DayNear(Match found, NoteRow row) => Day(found) is { } day && Math.Abs(day.DayNumber - row.Date.DayNumber) <= MaxDaysApart ? day : null;

    private static DateOnly? Day(Match found)
    {
        int Number(string group) => int.Parse(found.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);
        var (year, month, day) = (Number("year"), Array.IndexOf(Months, found.Groups["month"].Value) + 1, Number("day"));
        return month > 0 && year > 0 && day > 0 && day <= DateTime.DaysInMonth(year, month) ? new(year, month, day) : null;
    }
}
