using System.Globalization;

namespace Prospera.Server.Imports.Parsing;

/// <summary>Reads the bank and credit card sections of a QIF file. Dates are day first. QIF has no balances or ids.</summary>
public static class QifParser
{
    private static readonly string[] DateFormats = ["d/M/yyyy", "d/M/yy", "d/M/y", "yyyy/M/d"];

    private enum Section
    {
        None,
        Account,
        Transactions,
        Other,
    }

    public static ParsedFile Parse(byte[] content)
    {
        var rows = new List<ParsedRow>();
        var problems = new List<ProblemRow>();
        var accountsWithRows = new HashSet<string>(StringComparer.Ordinal);
        var fields = new Dictionary<char, string>();
        var section = Section.None;
        var account = "";
        int line = 0, recordLine = 0;

        using var reader = new StringReader(ImportText.Decode(content));
        while (reader.ReadLine() is { } text)
        {
            line++;
            text = text.Trim();
            if (text.Length == 0) continue;
            if (text[0] == '!')
            {
                EndRecord();
                section = SectionOf(text) ?? section;
            }
            else if (text[0] == '^')
            {
                EndRecord();
            }
            else if (section == Section.Account && text[0] == 'N')
            {
                account = text[1..].Trim();
            }
            else if (section == Section.Transactions && text[0] is 'D' or 'T' or 'U' or 'P' or 'M')
            {
                if (fields.Count == 0) recordLine = line;
                fields.TryAdd(text[0], text[1..]);
            }
        }

        EndRecord();
        if (section == Section.None) throw ImportText.Unrecognised();
        if (rows.Count + problems.Count == 0) throw ImportText.NoRows();
        if (accountsWithRows.Count > 1) throw new ImportFileException("The file has more than one account. Export each account to its own file.");
        return new ParsedFile(rows, problems, null, null);

        void EndRecord()
        {
            if (fields.Count == 0) return;
            if (rows.Count + problems.Count >= ImportText.MaxRows) throw ImportText.TooManyRows();
            accountsWithRows.Add(account);
            if (ReadRow(fields, recordLine, out var row) is { } problem) problems.Add(new ProblemRow(recordLine, problem));
            else rows.Add(row!);
            fields.Clear();
        }
    }

    private static string? ReadRow(Dictionary<char, string> fields, int line, out ParsedRow? row)
    {
        row = null;
        if (!TryReadDate(fields.GetValueOrDefault('D') ?? "", out var date)) return ImportText.DateProblem;
        if ((fields.GetValueOrDefault('T') ?? fields.GetValueOrDefault('U')) is not { } amount) return "There is no amount.";
        if (MoneyText.Read(amount, out var cents) is { } problem) return problem;
        if (ImportText.Description(fields.GetValueOrDefault('P'), fields.GetValueOrDefault('M')) is not { } description) return ImportText.DescriptionProblem;
        row = new ParsedRow(line, date, cents, description, null);
        return null;
    }

    /// <summary>25/12/2026, 25-12-26, or Quicken's 25/12'26 and 25/12' 6.</summary>
    private static bool TryReadDate(string text, out DateOnly date)
    {
        date = default;
        if (text.Length > 20) return false;
        var plain = text.Replace(" ", "", StringComparison.Ordinal).Replace('\'', '/').Replace('-', '/').Replace('.', '/');
        return DateOnly.TryParseExact(plain, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>Null for lines such as !Option and !Clear, which start nothing.</summary>
    private static Section? SectionOf(string header)
    {
        if (header.StartsWith("!Account", StringComparison.OrdinalIgnoreCase)) return Section.Account;
        if (!header.StartsWith("!Type:", StringComparison.OrdinalIgnoreCase)) return null;
        var type = header.AsSpan(6).Trim();
        return type.Equals("Bank", StringComparison.OrdinalIgnoreCase) || type.Equals("CCard", StringComparison.OrdinalIgnoreCase) ? Section.Transactions : Section.Other;
    }
}
