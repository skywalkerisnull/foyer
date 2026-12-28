using System.Globalization;
using System.Text.RegularExpressions;

namespace Prospera.Server.Imports.Parsing;

/// <summary>
/// Reads a CSV file by its mapping. A file with only problems is returned, not refused: the mapping may be what's wrong, and
/// the preview is where it is corrected.
/// </summary>
public static partial class CsvParser
{
    public static ParsedFile Parse(byte[] content, CsvMapping mapping) => Parse(content, mapping, null);

    /// <summary>As <see cref="Parse(byte[], CsvMapping)"/>, of only the rows that start on these lines, when given.</summary>
    internal static ParsedFile Parse(byte[] content, CsvMapping mapping, IReadOnlySet<int>? lines)
    {
        var rows = new List<ParsedRow>();
        var balances = new List<long?>();
        var problems = new List<ProblemRow>();
        var text = ImportText.Decode(content);
        var foreign = new List<string>();
        int? currencyColumn = null, categoryColumn = null;
        // Lines above the names, such as the account's number, are not rows.
        var toSkip = mapping.HasHeader ? Math.Max(0, CsvAccount.HeaderIndex([.. CsvReader.Read(text).Take(20)])) + 1 : 0;
        foreach (var record in CsvReader.Read(text))
        {
            if (toSkip > 0)
            {
                if (--toSkip == 0) (currencyColumn, categoryColumn) = (CsvAccount.CurrencyColumn(record, mapping), BankWords.Column(record));
                continue;
            }

            if (lines?.Contains(record.Line) == false) continue;

            if (rows.Count + problems.Count >= ImportText.MaxRows) throw ImportText.TooManyRows();
            ParsedRow? row = null;
            if ((record.Problem ?? ReadRow(record, mapping, out row)) is { } problem)
            {
                problems.Add(new ProblemRow(record.Line, problem));
                continue;
            }

            if (FileCurrency.Other(record.Cell(currencyColumn)) is { } other)
            {
                foreign.Add(other);
                problems.Add(new ProblemRow(record.Line, FileCurrency.Problem(other)));
                continue;
            }

            rows.Add(categoryColumn is null ? row! : row! with { BankCategory = BankWords.Read(record.Cell(categoryColumn)) });
            balances.Add(MoneyText.Read(record.Cell(mapping.BalanceColumn), out var balance) is null ? balance : null);
        }

        if (rows.Count + problems.Count == 0) throw ImportText.NoRows();
        if (rows.Count == 0 && foreign.Count > 0) throw FileCurrency.Refused(foreign.Distinct().Count() == 1 ? foreign[0] : FileCurrency.Several);

        // Where amounts are flipped the balance usually is too (a card's debt shown as positive), but not always.
        IReadOnlyList<IReadOnlyList<long?>> ways = mapping.FlipSigns ? [[.. balances.Select(b => -b)], balances] : [balances];
        foreach (var way in ways)
        {
            if (BalanceChain.Ends(rows, way) is { } ends) return new ParsedFile(rows, problems, ends.Closing, ends.Opening);
        }

        var each = ways.Select(way => BalanceChain.EachEnd(rows, way)).FirstOrDefault(e => e != default);
        return new ParsedFile(rows, problems, each.Closing, each.Opening);
    }

    /// <summary>
    /// Reads a date as the format says, also with one-digit days and months or a time after it. A month's name may be whole or
    /// shortened in any usual way: Australian English has "June", "July" and "Sept" where .NET's own short names have three letters.
    /// </summary>
    internal static bool TryReadDate(string text, string format, out DateOnly date)
    {
        if (format.Contains("MMM", StringComparison.Ordinal))
        {
            format = format.Replace("MMMM", "MMM", StringComparison.Ordinal);
            text = MonthName().Replace(text, m => m.Value[..3], 1);
        }

        var lenient = format.Contains("ddMM", StringComparison.Ordinal) || format.Contains("MMdd", StringComparison.Ordinal)
            ? format
            : format.Replace("dd", "d", StringComparison.Ordinal);
        if (lenient != format && !format.Contains("MMM", StringComparison.Ordinal)) lenient = lenient.Replace("MM", "M", StringComparison.Ordinal);

        date = default;
        if (lenient.Length == 0) return false;
        if (DateOnly.TryParseExact(text, lenient, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        var time = text.IndexOfAny([' ', 'T']);
        return time > 0 && !lenient.Contains(' ') && DateOnly.TryParseExact(text.AsSpan(0, time), lenient, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string? ReadRow(CsvRecord record, CsvMapping mapping, out ParsedRow? row)
    {
        row = null;
        if (!TryReadDate(record.Cell(mapping.DateColumn), mapping.DateFormat, out var date)) return ImportText.DateProblem;
        if (ReadAmount(record, mapping, out var cents) is { } problem) return problem;
        if (ImportText.Description(record.Cell(mapping.DescriptionColumn)) is not { } description) return ImportText.DescriptionProblem;
        row = new ParsedRow(record.Line, date, mapping.FlipSigns ? -cents : cents, description, null);
        return null;
    }

    private static string? ReadAmount(CsvRecord record, CsvMapping mapping, out long cents)
    {
        cents = 0;
        if (mapping.AmountColumn is not null)
        {
            var amount = record.Cell(mapping.AmountColumn);
            return amount.Length == 0 ? "There is no amount." : MoneyText.Read(amount, out cents);
        }

        var debit = record.Cell(mapping.DebitColumn);
        var credit = record.Cell(mapping.CreditColumn);
        if (debit.Length + credit.Length == 0) return "There is no amount.";
        long debitCents = 0, creditCents = 0;
        if (debit.Length > 0 && MoneyText.Read(debit, out debitCents) is { } debitProblem) return debitProblem;
        if (credit.Length > 0 && MoneyText.Read(credit, out creditCents) is { } creditProblem) return creditProblem;
        if (debitCents != 0 && creditCents != 0) return "There is both a debit and a credit.";
        if (creditCents < 0) return "The credit is negative.";
        cents = debitCents != 0 ? -Math.Abs(debitCents) : creditCents; // some banks write debits as negative, some don't
        return null;
    }

    [GeneratedRegex(@"(?<![a-z])(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)(?![a-z])\.?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MonthName();
}
