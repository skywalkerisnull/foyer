using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Imports;

/// <summary>What a draft holds beside what its account has.</summary>
/// <param name="FirstImport">Whether the account has no transactions at all.</param>
internal sealed record ImportReading(ParsedFile File, IReadOnlyList<PlannedRow> Plan, bool FirstImport)
{
    /// <summary>The date of the earliest row that isn't in the account already; null when there is none.</summary>
    public DateOnly? Earliest => Plan.Where(p => p.State != RowState.AlreadyImported).Min(p => (DateOnly?)p.Row.Date);
}

/// <summary>Reads files for import, and plans them against an account.</summary>
internal static class ImportReader
{
    private const int SampleRows = 5;
    private const int SampleMax = 80;

    private static readonly ParsedFile Nothing = new([], [], null, null);

    /// <summary>
    /// Reads the file, by the mapping when it is CSV; without one nothing is read. Rows that can't be saved become problems.
    /// Throws <see cref="ImportFileException"/> when the file as a whole can't be read.
    /// </summary>
    public static ParsedFile Read(ImportFormat format, byte[] content, CsvMapping? mapping, DateOnly today, int section = 0) =>
        ReadAll(format, content, mapping, today)[section];

    /// <summary>As <see cref="Read"/>, with a file for each account the file holds, always in the same order.</summary>
    /// <param name="limits">What it may hold, for one that's being uploaded.</param>
    public static IReadOnlyList<ParsedFile> ReadAll(ImportFormat format, byte[] content, CsvMapping? mapping, DateOnly today, ImportLimits? limits = null)
    {
        IReadOnlyList<ParsedFile> files = format switch
        {
            ImportFormat.Ofx => OfxParser.ParseAll(content, limits),
            ImportFormat.Qif => QifParser.ParseAll(content, limits),
            ImportFormat.Feed => throw new ArgumentOutOfRangeException(nameof(format), "What a feed fetched isn't a file."),
            _ => ForCsv(content, mapping, limits),
        };
        return [.. files.Select(f => Checked(f, today))];
    }

    private static IReadOnlyList<ParsedFile> ForCsv(byte[] content, CsvMapping? mapping, ImportLimits? limits) =>
        [.. CsvAccount.ReadAll(content, limits).Select(part => (mapping is null ? Nothing : CsvParser.Parse(content, mapping, part.Lines, limits)) with { Account = part.Account })];

    /// <summary>
    /// How a draft's file is read once it is given an account: by the columns somebody chose for it, else as that account's last file was, else as guessed.
    /// </summary>
    public static CsvMapping? MappingFor(CsvMapping? own, bool isChosen, CsvMapping? remembered, byte[] content, DateOnly today) =>
        isChosen ? own : ChooseMapping(content, remembered, today);

    /// <summary>The remembered mapping when it reads at least one row, otherwise a guess; null when there is none.</summary>
    public static CsvMapping? ChooseMapping(byte[] content, CsvMapping? remembered, DateOnly today)
    {
        if (remembered is not null)
        {
            try
            {
                if (Read(ImportFormat.Csv, content, remembered, today).Rows.Count > 0) return remembered;
            }
            catch (ImportFileException)
            {
                // The guess has its own say on whether the file can be read.
            }
        }

        return CsvMappingGuesser.Guess(content);
    }

    /// <summary>Whether a CSV file has anything on any line.</summary>
    public static bool HasRecords(byte[] content) => CsvReader.Read(ImportText.Decode(content)).Any();

    /// <param name="stands">What the account opens with, and comes to on the file's last date; without it the file's balance has no say.</param>
    public static async Task<ImportReading> PlanAsync(
        ProsperaDbContext db, Guid accountId, ParsedFile file, int similarDays, CancellationToken ct, IReadOnlySet<int>? insisted = null, ((DateOnly, long) Opening, long? Balance)? stands = null)
    {
        var (existing, isFirst) = await ExistingAsync(db, accountId, file, similarDays, ct);
        var work = new LongWork(ct);
        var plan = ImportPlanner.Plan(file.Rows, existing, similarDays, insisted, similarDays >= Feeds.FeedPlan.ApartDays, work);
        return new(file, stands is var (opening, balance) ? ImportPlanner.Separate(file, plan, existing, opening, balance, work) : plan, isFirst);
    }

    /// <summary>What the account has that the file's rows could be, with its last transaction, and whether it has no transactions at all.</summary>
    public static async Task<(IReadOnlyList<ExistingRow> Rows, bool IsFirst)> ExistingAsync(ProsperaDbContext db, Guid accountId, ParsedFile file, int similarDays, CancellationToken ct)
    {
        var transactions = db.Transactions.Where(t => t.AccountId == accountId);
        if (file.Rows.Count == 0) return ([], !await transactions.AnyAsync(ct));

        // As far as a repeat may be asked about, and never less than what the balances are checked with.
        var around = Math.Max(similarDays, ImportPlanner.AroundDays);
        var from = file.Rows.Min(r => r.Date).AddDays(-around);
        var to = file.Rows.Max(r => r.Date).AddDays(around);
        var bankIds = file.Rows.Where(r => r.BankId is not null).Select(r => r.BankId).Distinct().ToList();
        var existing = await transactions.Where(t => t.Date >= from && t.Date <= to)
            .Select(t => new ExistingRow(t.Id, t.Date, t.AmountCents, t.MatchText, t.BankId, t.Occurrence, false)).ToListAsync(ct);
        if (bankIds.Count > 0)
        {
            existing.AddRange(await transactions.Where(t => (t.Date < from || t.Date > to) && bankIds.Contains(t.BankId))
                .Select(t => new ExistingRow(t.Id, t.Date, t.AmountCents, t.MatchText, t.BankId, t.Occurrence, false)).ToListAsync(ct));
        }

        // The last one there is as well, which says whether the file goes on from there.
        var latest = await transactions.OrderByDescending(t => t.Date).ThenByDescending(t => t.Id)
            .Select(t => new ExistingRow(t.Id, t.Date, t.AmountCents, t.MatchText, t.BankId, t.Occurrence, false)).FirstOrDefaultAsync(ct);
        if (latest is not null && !existing.Exists(e => e.Id == latest.Id)) existing.Add(latest);
        // What people have said before about rows like these.
        existing.AddRange(await db.ImportAnswers
            .Where(a => ((a.Date >= from && a.Date <= to) || bankIds.Contains(a.BankId)) && transactions.Any(t => t.Id == a.TransactionId))
            .OrderBy(a => a.Id)
            .Select(a => new ExistingRow(a.TransactionId, a.Date, a.AmountCents, a.MatchText, a.BankId, 0, true)).ToListAsync(ct));
        return (existing, latest is null);
    }

    /// <summary>What each column holds, for choosing a mapping. Account numbers are reduced, as they are in descriptions.</summary>
    public static IEnumerable<CsvColumn> Columns(byte[] content, CsvMapping? mapping)
    {
        var all = CsvReader.Read(ImportText.Decode(content)).Where(r => r.Problem is null).Take(SampleRows + 20).ToList();
        var records = all.Skip(mapping is { HasHeader: false } ? 0 : Math.Max(0, CsvAccount.HeaderIndex(all))).Take(SampleRows + 1).ToList();
        var header = mapping is { HasHeader: true } && records.Count > 0 ? records[0] : (CsvRecord?)null;
        var rows = records.Skip(header is null ? 0 : 1).Take(SampleRows).ToList();
        var width = records.Count == 0 ? 0 : records.Max(r => r.Cells.Count);
        for (var i = 0; i < width; i++)
        {
            yield return new CsvColumn { Index = i, Name = Shown(header?.Cell(i) ?? "", false), Samples = { rows.Select(r => Shown(r.Cell(i), i == mapping?.DateColumn)) } };
        }

        string Shown(string cell, bool isDate)
        {
            // A date or an amount with a decimal point isn't an account number, though it may have as many digits.
            var plain = (isDate && CsvParser.TryReadDate(cell, mapping!.DateFormat, out _)) || (cell.Contains('.') && MoneyText.Read(cell, out _) is null);
            return Shorten(plain ? cell : ImportText.Description(cell) ?? "", SampleMax);
        }
    }

    /// <summary>The file's name without its folder, account numbers or anything that can't be shown.</summary>
    public static string FileName(string name)
    {
        var last = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var clean = Shorten(ImportText.Description(last) ?? "", ImportEntity.FileNameMax);
        return clean.Length == 0 ? "file" : clean;
    }

    /// <summary>Makes problems of rows an account can't hold, and fits descriptions to their column so they compare as stored.</summary>
    internal static ParsedFile Checked(ParsedFile file, DateOnly today)
    {
        var rows = new List<ParsedRow>(file.Rows.Count);
        var problems = file.Problems.ToList();
        var onlyFutureDropped = true;
        foreach (var row in file.Rows)
        {
            if (row.Date <= today && (row.Date.Year < Fields.EarliestYear || row.AmountCents is < -Fields.MaxCents or > Fields.MaxCents)) onlyFutureDropped = false;
            if (row.Date.Year < Fields.EarliestYear || row.Date > today) problems.Add(new(row.Line, "The date is in the future or too long ago."));
            else if (row.AmountCents is < -Fields.MaxCents or > Fields.MaxCents) problems.Add(new(row.Line, "The amount is too large."));
            else rows.Add(row with { Description = Shorten(row.Description, TransactionEntity.DescriptionMax) });
        }

        if (rows.Count == file.Rows.Count) return file;
        // The file's closing balance has the dropped rows in it. Its opening balance comes before them, unless one is too old.
        return file with { Rows = rows, Problems = problems, ClosingBalanceCents = null, ImpliedOpeningCents = onlyFutureDropped ? file.ImpliedOpeningCents : null };
    }

    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        // Never half of a character that takes two.
        return text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)].TrimEnd();
    }
}
