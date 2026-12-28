using System.Text.RegularExpressions;
using Prospera.Contracts.V1;

namespace Prospera.Server.Imports.Parsing;

/// <summary>
/// What a file says about the account it is from. <see cref="Number"/> and <see cref="Bsb"/> are only for making a keyed
/// fingerprint: they are never stored, logged, shown or sent. Not a record, so that nothing prints them by accident.
/// </summary>
public sealed partial class FileAccount
{
    private const int NameMax = 100;

    public static readonly FileAccount Unknown = new();

    /// <summary>The whole account or card number, digits only, leading zeros kept; null when the file doesn't give one in full.</summary>
    public string? Number { get; init; }

    /// <summary>The six digits of the BSB, when the file gives one apart from the number.</summary>
    public string? Bsb { get; init; }

    public string? LastFour { get; init; }

    public AccountKind? Kind { get; init; }

    /// <summary>The bank's name, without account numbers.</summary>
    public string? Bank { get; init; }

    /// <summary>What the file calls the account, without account numbers.</summary>
    public string? Name { get; init; }

    /// <summary>The digits came from the file's name, not from inside it: a hint, never grounds for a warning.</summary>
    public bool FromFileName { get; init; }

    public bool SaysAnything => LastFour is not null || Kind is not null || Bank is not null || Name is not null;

    /// <summary>Puts together what a file's parts say: number, BSB, name, bank and kind as text.</summary>
    public static FileAccount Of(string? number, string? bsb = null, string? name = null, string? bank = null, AccountKind? kind = null)
    {
        var (full, inBsb, lastFour) = ReadNumber(number);
        var bsbDigits = Digits(bsb) is { Length: 6 } six ? six : inBsb;
        var shownName = Shown(name);
        // "Everyday 4821": the name is where some banks put the ending.
        lastFour ??= name is null ? null : TrailingDigits().Match(name) is { Success: true } match ? match.Value[^4..] : null;
        return new()
        {
            Number = full,
            Bsb = full is null ? null : bsbDigits,
            LastFour = lastFour,
            Kind = kind ?? KindOf(name),
            Bank = Shown(bank),
            Name = shownName,
        };
    }

    /// <summary>
    /// A number as a bank writes it: with spaces or hyphens, perhaps a BSB in front, or partly hidden. A hidden or short one gives
    /// only its last four digits.
    /// </summary>
    internal static (string? Number, string? Bsb, string? LastFour) ReadNumber(string? text)
    {
        // Spreadsheets get ="0012345" to keep the zeros.
        var value = (text ?? "").Trim().Trim('=', '"', '\'').Trim();
        if (value.Length is 0 or > 64) return default;
        if (Masked().IsMatch(value)) return (null, null, Ending().Match(value) is { Success: true } end ? Digits(end.Value)![^4..] : null);
        if (!Plain().IsMatch(value)) return default;
        string? bsb = null;
        if (WithBsb().Match(value) is { Success: true } parts) (bsb, value) = (Digits(parts.Groups["bsb"].Value), parts.Groups["number"].Value);
        var digits = Digits(value);
        return digits switch
        {
            { Length: >= 6 } => (digits, bsb, digits[^4..]),
            { Length: 4 or 5 } => (null, null, digits[^4..]),
            _ => default,
        };
    }

    /// <summary>A long number as a spreadsheet writes it once the file has been saved from one, such as 1.23E+08: most of it is gone.</summary>
    internal static bool IsShortened(string? text) => Shortened().IsMatch((text ?? "").Trim().Trim('=', '"', '\'').Trim());

    /// <summary>The kind the words suggest; null when they don't.</summary>
    internal static AccountKind? KindOf(string? text)
    {
        if (text is null) return null;
        bool Has(params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Has("credit card", "creditcard", "visa", "mastercard", "ccard", "amex")) return AccountKind.CreditCard;
        if (Has("mortgage", "home loan")) return AccountKind.Mortgage;
        if (Has("car loan")) return AccountKind.CarLoan;
        if (Has("offset")) return AccountKind.Offset;
        if (Has("saving", "saver")) return AccountKind.Savings;
        return null;
    }

    /// <summary>
    /// The last four digits of the one long number in a file's name, dates left aside; null when there is none or more than one.
    /// </summary>
    public static string? EndingInFileName(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name[(name.LastIndexOfAny(['/', '\\']) + 1)..]);
        var endings = DigitRun().Matches(DateInName().Replace(stem, " "))
            .Select(m => m.Value).Where(v => v.Length >= 4 && !(v.Length == 4 && (v.StartsWith("19", StringComparison.Ordinal) || v.StartsWith("20", StringComparison.Ordinal))))
            .Select(v => v[^4..]).Distinct().ToList();
        return endings.Count == 1 ? endings[0] : null;
    }

    private static string? Digits(string? text) => text is null ? null : string.Concat(text.Where(char.IsAsciiDigit));

    private static string? Shown(string? text)
    {
        var clean = ImportText.Description((text ?? "").Trim());
        if (string.IsNullOrEmpty(clean)) return null;
        return clean.Length <= NameMax ? clean : clean[..NameMax].TrimEnd();
    }

    [GeneratedRegex(@"^[0-9][0-9 \-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();

    [GeneratedRegex(@"^(?<bsb>[0-9]{3}-[0-9]{3})[ \-]*(?<number>[0-9][0-9 \-]{3,})$", RegexOptions.CultureInvariant)]
    private static partial Regex WithBsb();

    [GeneratedRegex(@"^[0-9xX*•# \-.]*[xX*•#][0-9xX*•# \-.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Masked();

    [GeneratedRegex(@"^[0-9](?:[.,][0-9]+)?E\+?[0-9]{1,2}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Shortened();

    // Four digits at the very end of a hidden number.
    [GeneratedRegex(@"[0-9]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex Ending();

    [GeneratedRegex(@"[0-9]{4,}$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingDigits();

    [GeneratedRegex("[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRun();

    [GeneratedRegex(
        @"(?<!\d)(?:(?:19|20)\d\d[\-_. ]?(?:0[1-9]|1[0-2])[\-_. ]?(?:0[1-9]|[12]\d|3[01])|(?:0[1-9]|[12]\d|3[01])[\-_. ]?(?:0[1-9]|1[0-2])[\-_. ]?(?:19|20)\d\d|\d{1,2}[\-_. ]\d{1,2}[\-_. ]\d{2,4}|\d{0,2}[\-_ ]?(?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*[\-_ ]?(?:19|20)\d\d)(?!\d)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DateInName();
}
