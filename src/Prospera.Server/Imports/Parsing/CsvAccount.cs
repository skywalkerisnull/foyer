using System.Text.RegularExpressions;

namespace Prospera.Server.Imports.Parsing;

/// <summary>
/// What a CSV file says about its account: in columns that hold one value all the way down, or on lines above the column names.
/// It goes by general words for these things, not by any one bank's layout.
/// </summary>
internal static partial class CsvAccount
{
    private const int HeaderWithin = 20;

    private static readonly string[] NumberNames = ["account number", "account no", "account num", "account #", "account", "bank account", "card number", "card no", "card"];
    private static readonly string[] BsbNames = ["bsb", "bsb number", "bsb no"];
    private static readonly string[] NameNames = ["account name", "account nickname", "account type", "card name"];
    private static readonly string[] BankNames = ["bank", "bank name", "institution", "financial institution"];

    /// <summary>
    /// Where the column names are: the first line near the top with three or more cells, one of them naming a date, and none of
    /// them a date. -1 when there is none.
    /// </summary>
    public static int HeaderIndex(IReadOnlyList<CsvRecord> records)
    {
        for (var i = 0; i < Math.Min(records.Count, HeaderWithin); i++)
        {
            var cells = records[i].Cells.Select(Clean).Where(c => c.Length > 0).ToList();
            if (cells.Count >= 3 && cells.Exists(c => c == "date" || c.EndsWith(" date", StringComparison.Ordinal) || c.StartsWith("date ", StringComparison.Ordinal))
                && !cells.Exists(IsDate))
            {
                return i;
            }
        }

        return -1;
    }

    public static FileAccount Read(byte[] content)
    {
        var records = CsvReader.Read(ImportText.Decode(content)).Where(r => r.Problem is null).ToList();
        var header = HeaderIndex(records);
        var firstDated = records.FindIndex(r => r.Cells.Any(IsDate));
        var above = header >= 0 ? header : firstDated < 0 ? 0 : firstDated;

        string? number = null, bsb = null, name = null, bank = null;
        if (header >= 0)
        {
            var names = records[header].Cells.Select(Clean).ToList();
            var rows = records.Skip(header + 1).Where(r => r.Cells.Any(IsDate)).ToList();
            string? Column(string[] wanted)
            {
                var at = names.FindIndex(n => wanted.Contains(n));
                if (at < 0) return null;
                var values = rows.Select(r => r.Cell(at)).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).Take(2).ToList();
                return values.Count == 1 ? values[0] : null;
            }

            (number, bsb, name, bank) = (Column(NumberNames), Column(BsbNames), Column(NameNames), Column(BankNames));
        }

        foreach (var record in records.Take(Math.Min(above, HeaderWithin)))
        {
            var cells = record.Cells.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
            for (var i = 0; i < cells.Count; i++)
            {
                // "Account Number,12345678" in two cells.
                var label = Clean(cells[i]).TrimEnd(':', ' ');
                if (i + 1 < cells.Count)
                {
                    if (NumberNames.Contains(label)) number ??= cells[i + 1];
                    else if (BsbNames.Contains(label)) bsb ??= cells[i + 1];
                    else if (NameNames.Contains(label)) name ??= cells[i + 1];
                    else if (BankNames.Contains(label)) bank ??= cells[i + 1];
                }

                // "BSB: 062-000 Account: 12345678" in one.
                foreach (Match match in Labelled().Matches(cells[i]))
                {
                    if (match.Groups["bsb"].Success) bsb ??= match.Groups["bsb"].Value;
                    else number ??= match.Groups["number"].Value.Trim(' ', '-');
                }

                if (NamedInCell().Match(cells[i]) is { Success: true } named) name ??= named.Groups["name"].Value;
            }
        }

        // A column headed "Account" may hold its name rather than its number.
        if (number is not null && FileAccount.ReadNumber(number) == default)
        {
            name ??= number;
            number = null;
        }

        var account = FileAccount.Of(number, bsb, name, bank);
        return account.SaysAnything ? account : FileAccount.Unknown;
    }

    private static string Clean(string cell) => string.Join(' ', cell.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool IsDate(string cell) => AnyDate().IsMatch(cell.Trim());

    [GeneratedRegex(
        @"^(?:\d{1,2}[/\-. ](?:\d{1,2}|[A-Za-z]{3,9})[/\-. ]\d{2,4}|\d{4}[/\-]\d{1,2}[/\-]\d{1,2}|(?:19|20)\d{6})(?:[ T].*)?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex AnyDate();

    [GeneratedRegex(
        @"\b(?:bsb(?:\s*(?:number|no\.?))?\s*[:#]?\s*(?<bsb>\d{3}-?\d{3})|(?:account|card)\s*(?:(?:number|no\.?|num|#)\s*)?[:#]?\s*(?<number>[\dxX*•#][\dxX*•#\- ]{3,}))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Labelled();

    [GeneratedRegex(@"\baccount\s*name\s*:\s*(?<name>[^,;]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NamedInCell();
}
