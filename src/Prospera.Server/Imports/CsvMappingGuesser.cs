using Prospera.Server.Imports.Parsing;

namespace Prospera.Server.Imports;

/// <summary>
/// Guesses a CSV file's mapping from its header names and what its first rows look like. The bank layouts it aims at are from
/// general knowledge, not checked against current exports, so they may be out of date; the user can correct any part of the guess:
/// <list type="bullet">
/// <item>CommBank, no header: date, amount, description, balance.</item>
/// <item>ANZ, no header: date, amount, description.</item>
/// <item>NAB: Date, Amount, Account Number, (blank), Transaction Type, Transaction Details, Balance, Category, Merchant Name.</item>
/// <item>Westpac: Bank Account, Date, Narrative, Debit Amount, Credit Amount, Balance, Categories, Serial.</item>
/// <item>ING and Macquarie: a date, a description, and debit and credit columns in either order, then a balance.</item>
/// </list>
/// Signs are never guessed to need flipping.
/// </summary>
public static class CsvMappingGuesser
{
    private const int SampleSize = 100;

    // Earlier wins a tie, so a date that could be read two ways is day first.
    private static readonly string[] DateFormats =
    [
        "dd/MM/yyyy", "dd/MM/yy", "dd-MM-yyyy", "dd-MM-yy", "dd.MM.yyyy", "yyyy-MM-dd", "yyyy/MM/dd",
        "dd MMM yyyy", "dd MMM yy", "dd-MMM-yyyy", "dd-MMM-yy", "dd MMMM yyyy", "yyyyMMdd", "MM/dd/yyyy", "MM/dd/yy", "MM-dd-yyyy",
    ];

    private static readonly string[] DateNames = ["date", "transaction date"];
    private static readonly string[] DescriptionNames =
        ["description", "transaction details", "transaction description", "narrative", "details", "narration", "particulars", "payee", "merchant name", "memo"];

    /// <summary>Null when no date, description and amount can be made out.</summary>
    public static CsvMapping? Guess(byte[] content)
    {
        var sample = CsvReader.Read(ImportText.Decode(content)).Where(r => r.Problem is null).Take(SampleSize).ToList();
        var width = sample.Count == 0 ? 0 : sample.Max(r => r.Cells.Count);

        var dates = Enumerable.Range(0, width).Select(column => (Column: column, Best: BestFormat(sample, column))).Where(d => d.Best.Count > 0).ToList();
        if (dates.Count == 0) return null;
        var mostDates = dates.Max(d => d.Best.Count);
        dates.RemoveAll(d => d.Best.Count * 2 < mostDates);

        var firstRow = sample.FindIndex(r => dates.Exists(d => CsvParser.TryReadDate(r.Cell(d.Column), d.Best.Format, out _)));
        // Lines above the names, if any, will show as problems.
        var names = Enumerable.Range(0, width).Select(c => firstRow > 0 ? sample[firstRow - 1].Cell(c).ToLowerInvariant() : "").ToList();
        var date = dates.OrderBy(d => Rank(DateNames, names[d.Column])).ThenByDescending(d => d.Best.Count).ThenBy(d => d.Column).First();
        var rows = sample.Where(r => CsvParser.TryReadDate(r.Cell(date.Column), date.Best.Format, out _)).ToList();
        var others = Enumerable.Range(0, width).Where(c => dates.TrueForAll(d => d.Column != c)).ToList();

        var money = others.Where(c => IsMoney(rows, c)).ToList();
        if (Amounts(rows, names, others, money) is not { } amounts) return null;

        var taken = new[] { amounts.Amount, amounts.Debit, amounts.Credit, amounts.Balance };
        var texts = others.Where(c => !taken.Contains(c) && !money.Contains(c) && rows.Exists(r => r.Cell(c).Length > 0)).ToList();
        if (texts.Count == 0) return null;
        var description = texts.OrderBy(c => Rank(DescriptionNames, names[c])).ThenByDescending(c => rows.Sum(r => r.Cell(c).Length)).First();

        return new CsvMapping(firstRow > 0, date.Column, description, amounts.Amount, amounts.Debit, amounts.Credit, amounts.Balance, date.Best.Format, false);
    }

    private static (int? Amount, int? Debit, int? Credit, int? Balance)? Amounts(List<CsvRecord> rows, List<string> names, List<int> others, List<int> money)
    {
        // A named column may be empty in every sampled row, such as credits on a card.
        var usable = others.Where(c => money.Contains(c) || rows.TrueForAll(r => r.Cell(c).Length == 0)).ToList();
        int? Named(params string[] parts) => usable.Where(c => parts.Any(p => names[c].Contains(p, StringComparison.Ordinal))).Select(c => (int?)c).FirstOrDefault();

        var balance = Named("balance");
        var debit = Named("debit", "withdrawal", "money out", "paid out");
        var credit = Named("credit", "deposit", "money in", "paid in");
        if (debit is not null && credit is not null && debit != credit) return (null, debit, credit, balance);

        var unnamed = money.Where(c => c != balance).ToList();
        var full = unnamed.Where(c => rows.TrueForAll(r => r.Cell(c).Length > 0)).ToList();
        var amount = unnamed.Where(c => names[c].Contains("amount", StringComparison.Ordinal) || names[c] == "value").Select(c => (int?)c).FirstOrDefault();
        if (amount is null)
        {
            // Two columns where each row fills exactly one are a debit and a credit, in that order.
            for (var i = 0; i + 1 < unnamed.Count; i++)
            {
                var (left, right) = (unnamed[i], unnamed[i + 1]);
                if (!rows.TrueForAll(r => (r.Cell(left).Length == 0) != (r.Cell(right).Length == 0))) continue;
                return (null, left, right, balance ?? full.Where(c => c > right).Select(c => (int?)c).FirstOrDefault());
            }

            if (full.Count == 0) return null;
            amount = full[0];
        }

        // Without names, the next column of money is the running balance.
        return (amount, null, null, balance ?? full.Where(c => c > amount && names[c].Length == 0).Select(c => (int?)c).FirstOrDefault());
    }

    private static (string Format, int Count) BestFormat(List<CsvRecord> sample, int column) =>
        DateFormats.Select(f => (Format: f, Count: sample.Count(r => CsvParser.TryReadDate(r.Cell(column), f, out _)))).MaxBy(f => f.Count);

    /// <summary>Every filled cell reads as money, and they aren't all long plain numbers, which are account or reference numbers.</summary>
    private static bool IsMoney(List<CsvRecord> rows, int column)
    {
        var cells = rows.Select(r => r.Cell(column)).Where(c => c.Length > 0).ToList();
        return cells.Count > 0 && cells.TrueForAll(c => MoneyText.Read(c, out _) is null) && !cells.TrueForAll(c => c.Length >= 6 && c.All(char.IsAsciiDigit));
    }

    private static int Rank(string[] wanted, string name)
    {
        var exact = Array.IndexOf(wanted, name);
        if (exact >= 0) return exact;
        return name.Length > 0 && Array.Exists(wanted, w => name.Contains(w, StringComparison.Ordinal)) ? wanted.Length : wanted.Length + 1;
    }
}
