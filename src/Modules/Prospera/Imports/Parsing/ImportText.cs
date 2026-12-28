using System.Globalization;
using System.Text;

namespace Prospera.Server.Imports.Parsing;

/// <summary>What the parsers share: decoding, cleaning descriptions, and how they refuse. How much a file may hold is <see cref="ImportLimits"/>.</summary>
internal static class ImportText
{
    private const int MaxDescription = 1_000;

    public const string DateProblem = "The date can't be read.";
    public const string DescriptionProblem = "The description is too long.";

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static ImportFileException TooManyRows(ImportLimits limits) => new($"The file has more than {limits.RowsText} rows. Export a shorter period.");

    public static ImportFileException TooManyAccounts(ImportLimits limits) => new($"The file has more than {limits.Accounts} accounts. Export fewer at a time.");

    public static ImportFileException Unrecognised() => new("The file isn't a bank file Prospera can read. Use CSV, OFX or QIF.");

    public static ImportFileException NoRows() => new("The file has no transactions.");

    /// <summary>UTF-8, falling back to Windows-1252. Refuses a file over the size limit before looking at it.</summary>
    public static string Decode(byte[] content, ImportLimits? limits = null)
    {
        limits ??= ImportLimits.Widest;
        if (content.Length > limits.Bytes) throw new ImportFileException(limits.TooLarge);
        try
        {
            return StrictUtf8.GetString(content).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Windows1252.GetString(content);
        }
    }

    /// <summary>One line without control or invisible characters or account numbers. Null when it is too long to be a description.</summary>
    public static string? Description(string? text)
    {
        var clean = new StringBuilder();
        foreach (var c in text ?? "")
        {
            // Invisible characters go first: one inside an account number would hide it from the reducer.
            if (char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) clean.Append(c);
            else if (clean.Length > 0 && clean[^1] != ' ') clean.Append(' ');
        }

        var reduced = AccountNumberReducer.Reduce(clean.ToString());
        return reduced.Length > MaxDescription ? null : reduced;
    }

    /// <summary>A payee and a memo as one description. Banks often repeat one in the other.</summary>
    public static string? Description(string? payee, string? memo)
    {
        payee = payee?.Trim() ?? "";
        memo = memo?.Trim() ?? "";
        if (memo.StartsWith(payee, StringComparison.OrdinalIgnoreCase)) return Description(memo);
        return Description(payee.StartsWith(memo, StringComparison.OrdinalIgnoreCase) ? payee : $"{payee} {memo}");
    }
}
