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
    private static readonly string[] CurrencyNames = ["currency", "currency code", "account currency"];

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

    /// <summary>An account a file holds, with the lines its rows start on; null for all of them.</summary>
    public sealed record Part(FileAccount Account, IReadOnlySet<int>? Lines);

    public static FileAccount Read(byte[] content) => ReadAll(content)[0].Account;

    /// <summary>
    /// One part, unless the column naming the account or its BSB holds more than one value: then one for each, in the order their
    /// first rows come. Throws <see cref="ImportFileException"/> for more than <see cref="ImportLimits.Accounts"/>.
    /// </summary>
    public static IReadOnlyList<Part> ReadAll(byte[] content, ImportLimits? limits = null)
    {
        limits ??= ImportLimits.Widest;
        // Any file past this has too many rows, whichever of its first lines are above them. CsvParser counts the rows themselves.
        var most = limits.Rows + HeaderWithin;
        var all = CsvReader.Read(ImportText.Decode(content, limits)).Take(most + 1).ToList();
        if (all.Count > most) throw ImportText.TooManyRows(limits);
        var records = all.FindAll(r => r.Problem is null);
        var header = HeaderIndex(records);
        var firstDated = records.FindIndex(r => r.Cells.Any(IsDate));
        var above = header >= 0 ? header : firstDated < 0 ? 0 : firstDated;

        string? number = null, bsb = null, name = null, bank = null;
        List<((string Number, string Bsb) Key, List<int> Lines)> groups = [];
        if (header >= 0)
        {
            var names = records[header].Cells.Select(Clean).ToList();
            var after = records.Skip(header + 1).ToList();
            var rows = after.Where(r => r.Cells.Any(IsDate)).ToList();
            string? Column(string[] wanted)
            {
                var at = names.FindIndex(n => wanted.Contains(n));
                if (at < 0) return null;
                var values = rows.Select(r => r.Cell(at)).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).Take(2).ToList();
                return values.Count == 1 ? values[0] : null;
            }

            (number, bsb, name, bank) = (Column(NumberNames), Column(BsbNames), Column(NameNames), Column(BankNames));
            var (numberAt, bsbAt) = (names.FindIndex(n => NumberNames.Contains(n)), names.FindIndex(n => BsbNames.Contains(n)));
            if (numberAt >= 0)
            {
                (string Number, string Bsb) KeyOf(CsvRecord r) => (r.Cell(numberAt).Trim(), bsbAt < 0 ? "" : r.Cell(bsbAt).Trim());
                // Totals and notes under the rows go with the first; a dated row that names no account is a part of its own.
                var keys = rows.Select(KeyOf).Where(k => k.Number.Length > 0).Distinct().Take(limits.Accounts + 1).ToList();
                if (keys.Count > limits.Accounts) throw ImportText.TooManyAccounts(limits);
                if (keys.Count > 1)
                {
                    groups = [.. after.GroupBy(r => r.Cells.Any(IsDate) ? KeyOf(r) is { Number.Length: > 0 } key ? key : ("", "") : keys[0])
                        .Select(g => (g.Key, g.Select(r => r.Line).ToList()))];
                }
            }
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
                    else if (CurrencyNames.Contains(label) && FileCurrency.Other(cells[i + 1]) is { } other) throw FileCurrency.Refused(other);
                }

                // "BSB: 062-000 Account: 12345678" in one.
                foreach (Match match in Labelled().Matches(cells[i]))
                {
                    if (match.Groups["bsb"].Success) bsb ??= match.Groups["bsb"].Value;
                    else number ??= match.Groups["number"].Value.Trim(' ', '-');
                }

                if (CurrencyInCell().Match(cells[i]) is { Success: true } said && FileCurrency.Other(said.Groups["code"].Value) is { } inOther) throw FileCurrency.Refused(inOther);
                if (NamedInCell().Match(cells[i]) is { Success: true } named) name ??= named.Groups["name"].Value;
            }
        }

        if (groups.Count < 2) return [new(Of(number, bsb, name, bank), null)];
        if (groups.Count > limits.Accounts) throw ImportText.TooManyAccounts(limits);
        return [.. groups.Select(g => new Part(
            g.Key.Number.Length == 0 ? FileAccount.Unknown : Of(g.Key.Number, g.Key.Bsb.Length > 0 ? g.Key.Bsb : null, null, bank), g.Lines.ToHashSet()))];
    }

    /// <summary>
    /// The column that says which currency each row is in; null when there is none. Refuses the file when the name of a column its
    /// amounts are read from says another. What an amount was in before it was converted has a longer name, and is passed over.
    /// </summary>
    public static int? CurrencyColumn(CsvRecord header, CsvMapping mapping)
    {
        foreach (var column in (int?[])[mapping.AmountColumn, mapping.DebitColumn, mapping.CreditColumn])
        {
            if (FileCurrency.OtherInName(header.Cell(column)) is { } other) throw FileCurrency.Refused(other);
        }

        var at = header.Cells.Select(Clean).ToList().FindIndex(n => CurrencyNames.Contains(n));
        return at < 0 ? null : at;
    }

    private static FileAccount Of(string? number, string? bsb, string? name, string? bank)
    {
        if (FileAccount.IsShortened(number)) number = null;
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

    [GeneratedRegex(@"\bcurrency\s*:\s*(?<code>[A-Za-z]{3})\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CurrencyInCell();

    [GeneratedRegex(@"\baccount\s*name\s*:\s*(?<name>[^,;]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NamedInCell();
}
