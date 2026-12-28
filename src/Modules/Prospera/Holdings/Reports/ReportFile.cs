using System.Globalization;
using System.Text;
using ExcelDataReader;
using Prospera.Server.Data;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Holdings.Reports;

/// <summary>What the report says is held of one security.</summary>
/// <param name="Row">Its row in the sheet, from 1, as a person would find it.</param>
/// <param name="AverageMicros">What a unit cost on average; null when it isn't said.</param>
internal sealed record ReportHolding(int Row, string Account, string Code, string Name, long UnitsE8, long? PriceMicros, DateOnly? PricedOn, long? AverageMicros)
{
    private readonly long? rounding;

    /// <summary>
    /// How far what the units cost can be from the average times the units, as the average is rounded: half of its last place for each, and a cent. Excel drops the noughts at the end, so one that
    /// ends sooner is taken to be in whole cents.
    /// </summary>
    public long RoundingCents
    {
        get
        {
            if (rounding is { } known) return known;
            if (AverageMicros is not { } average) return 0;
            var place = Whole.Dollar / 100;
            while (place > 1 && average % place != 0) place /= 10;
            return checked(Whole.Worth(Math.Abs(UnitsE8), place) / 2 + 1);
        }
        init => rounding = value;
    }
}

/// <summary>One movement in the report. Its amounts are without a sign: the movement's word says which way it went.</summary>
/// <param name="SettledCents">What moved in all, in Australian dollars; null when it isn't said.</param>
internal sealed record ReportTrade(
    int Row, string Account, string Code, string Name, DateOnly Date, string Movement, string? Reference, long UnitsE8, bool IsMinus, long? PriceMicros, long? ValueCents,
    long BrokerageCents, long? SettledCents);

/// <summary>What came out of a report, and how much of it doesn't come in.</summary>
/// <param name="Elsewhere">Rows that aren't on an Australian market in Australian dollars.</param>
/// <param name="IncomeRows">Rows of interest and dividends, which aren't read.</param>
/// <param name="Unreadable">The rows of the two sheets that couldn't be read, as people count rows.</param>
internal sealed record ReportFile(IReadOnlyList<ReportHolding> Holdings, IReadOnlyList<ReportTrade> Trades, int Elsewhere, int IncomeRows, IReadOnlyList<string> Unreadable)
{
    /// <summary>The largest file that is read, in bytes.</summary>
    public const int MostBytes = 8 * 1024 * 1024;
    /// <summary>The longest word for a movement. Real ones have a few words.</summary>
    public const int WordMax = 100;
    private const int MostRows = 20_000, MostColumns = 60, MostBlankRows = 500, HeadingsWithin = 15, MostSheets = 50;
    private const string HoldingsSheet = "Domestic Holdings", TradesSheet = "Domestic Portfolio Transactions";
    /// <summary>As the file has them, and as nabtrade's own list of what is in it does.</summary>
    private static readonly string[] Income = ["Interest", "Domestic Dividends", "Domestic Interest Distributions", "International Dividends", "Interest and dividends"];
    private static readonly string[] Abroad = ["International Holdings", "Int. Portfolio Transactions"];
    private static readonly HashSet<string> Used = new([HoldingsSheet, TradesSheet, .. Income, .. Abroad], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether all of what is held was read, so that what isn't among <see cref="Holdings"/> is held no more.</summary>
    public bool HasAllHoldings { get; init; }

    /// <summary>The codes that have a row among the trades that couldn't be read, or that wasn't in Australian dollars.</summary>
    public IReadOnlySet<string> CodesNotAllRead { get; init; } = new HashSet<string>();

    /// <summary>The broker's accounts that the rows are from, in capitals.</summary>
    public IReadOnlyCollection<string> AccountNumbers => [.. Holdings.Select(h => h.Account).Concat(Trades.Select(t => t.Account)).Where(a => a.Length > 0).Select(a => a.ToUpperInvariant()).Distinct()];

    /// <summary>How many of the broker's accounts the rows are from.</summary>
    public int Accounts => AccountNumbers.Count;

    /// <summary>The last day of any price or trade in it, which the units held can't be from before; null when nothing has a date.</summary>
    public DateOnly? LastDay => Holdings.Select(h => h.PricedOn).Concat(Trades.Select(t => (DateOnly?)t.Date)).Max();

    static ReportFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Whether a file starts as an old Excel file does.</summary>
    public static bool IsOldExcel(ReadOnlySpan<byte> content) => content.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);

    /// <exception cref="ImportFileException">It isn't a report that can be read. The message is for a person.</exception>
    public static ReportFile Read(byte[] content)
    {
        if (content.Length > MostBytes) throw new ImportFileException("The file is larger than 8 MB. Export a shorter period.");
        var sheets = Sheets(content);
        var (held, traded) = (sheets.GetValueOrDefault(HoldingsSheet), sheets.GetValueOrDefault(TradesSheet));
        if (held is null && traded is null) throw new ImportFileException("This Excel file isn't nabtrade's Transactions report. For a bank account, export CSV, OFX or QIF.");

        var (holdings, trades, unreadable, elsewhere) = (new List<ReportHolding>(), new List<ReportTrade>(), new List<string>(), 0);
        var notAllRead = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in held is null ? [] : Rows(held, HoldingsSheet, unreadable, null, "Code", "Quantity"))
        {
            if (Code(row["Code"]) is not { } code) elsewhere++;
            else if (!CanBeKept(code) || Number(row["Quantity"], 8) is not { } units || !IsCount(units)) unreadable.Add($"{HoldingsSheet}, row {row.Number}");
            else
            {
                holdings.Add(new(row.Number, Text(row["Account"]), code, Name(row["Description"]), units, Price(row["Market Price"]), Day(row["Market Price As At"]), Price(row["Average Price"])));
            }
        }

        foreach (var row in traded is null ? [] : Rows(traded, TradesSheet, unreadable, notAllRead, "Code", "Date", "Movement Type", "Quantity"))
        {
            if (Code(row["Code"]) is not { } code) elsewhere++;
            else if (Text(row["Exchange Currency"]) is not ("" or "AUD"))
            {
                elsewhere++;
                notAllRead.Add(code);
            }
            else if (Day(row["Date"]) is not { } date || Number(row["Quantity"], 8) is not { } units || units == 0 || !IsCount(units)
                || Text(row["Movement Type"]) is not { Length: > 0 and <= WordMax } movement || !CanBeKept(code) || Text(row["Confirmation Number"]).Length > HoldingEntryEntity.ReferenceMax
                || date.Year < Fields.EarliestYear || new[] { "Value", "Brokerage", "Other Fees", "Settlement Amount (AUD)" }.Any(money => Cents(row[money]) is < -Fields.MaxCents or > Fields.MaxCents))
            {
                unreadable.Add($"{TradesSheet}, row {row.Number}");
                notAllRead.Add(code);
            }
            else
            {
                var fees = Math.Abs(Cents(row["Brokerage"]) ?? 0) + Math.Abs(Cents(row["Other Fees"]) ?? 0);
                trades.Add(new(row.Number, Text(row["Account"]), code, Name(row["Description"]), date, movement, Text(row["Confirmation Number"]) is { Length: > 0 } reference ? reference : null,
                    Math.Abs(units), units < 0, Price(row["Transaction Price"]), Abs(Cents(row["Value"])), fees, Abs(Cents(row["Settlement Amount (AUD)"]))));
            }
        }

        elsewhere += Abroad.Sum(name => Count(sheets.GetValueOrDefault(name), "Code"));
        return new(holdings, OwnReferences(trades), elsewhere, Income.Sum(name => Count(sheets.GetValueOrDefault(name), "Date")), unreadable)
        {
            HasAllHoldings = held is not null && !unreadable.Any(row => row.StartsWith(HoldingsSheet, StringComparison.Ordinal)), CodesNotAllRead = notAllRead,
        };
    }

    /// <summary>The trades, without a reference that different ones share: a broker that puts the same in every row says nothing by it.</summary>
    internal static IReadOnlyList<ReportTrade> OwnReferences(IReadOnlyList<ReportTrade> trades)
    {
        var shared = trades.Where(t => t.Reference is not null).GroupBy(t => t.Reference!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.DistinctBy(t => (t.Code, t.Date, t.Movement, t.UnitsE8, t.ValueCents, t.SettledCents)).Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. trades.Select(t => t.Reference is { } reference && shared.Contains(reference) ? t with { Reference = null } : t)];
    }

    /// <summary>Without what is dated after a day, which can't have happened: those trades can't be read right, and such a price is nobody's.</summary>
    public ReportFile UpTo(DateOnly latest) => this with
    {
        Holdings = [.. Holdings.Select(h => h.PricedOn > latest ? h with { PriceMicros = null, PricedOn = null } : h)],
        Trades = [.. Trades.Where(t => t.Date <= latest)],
        Unreadable = [.. Unreadable, .. Trades.Where(t => t.Date > latest).Select(t => $"{TradesSheet}, row {t.Row}")],
        CodesNotAllRead = CodesNotAllRead.Union(Trades.Where(t => t.Date > latest).Select(t => t.Code)).ToHashSet(StringComparer.Ordinal),
    };

    private static Dictionary<string, List<object?[]>> Sheets(byte[] content)
    {
        return OrDamaged(() =>
        {
            using var reader = ExcelReaderFactory.CreateBinaryReader(new MemoryStream(content, writable: false));
            return Sheets(reader);
        });
    }

    /// <summary>What reading comes to. However the reader fails, the person is told the same.</summary>
    internal static T OrDamaged<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        // A damaged file fails in the reader in more ways than can be listed, and none of them says more to a person than this.
        catch (Exception ex) when (ex is not ImportFileException)
        {
            throw new ImportFileException("The Excel file can't be read. It may be damaged or have a password.");
        }
    }

    /// <summary>The sheets that are used, by name. Any other is passed over unread.</summary>
    internal static Dictionary<string, List<object?[]>> Sheets(IExcelDataReader reader)
    {
        var sheets = new Dictionary<string, List<object?[]>>(StringComparer.OrdinalIgnoreCase);
        var read = 0;
        do
        {
            if (++read > MostSheets) throw new ImportFileException("The Excel file has more than 50 sheets, so it isn't nabtrade's Transactions report.");
            var name = OneLine(reader.Name);
            if (!Used.Contains(name) || sheets.ContainsKey(name)) continue;
            var rows = new List<object?[]>();
            // A damaged file can say it goes on for ever with nothing in it.
            var blank = 0;
            while (blank < MostBlankRows && reader.Read())
            {
                if (rows.Count == MostRows) throw new ImportFileException("A sheet in the file has more than 20,000 rows. Export a shorter period.");
                var row = new object?[Math.Min(reader.FieldCount, MostColumns)];
                for (var i = 0; i < row.Length; i++) row[i] = reader.GetValue(i);
                blank = row.All(cell => cell is null) ? blank + 1 : 0;
                rows.Add(row);
            }

            sheets.Add(name, rows);
        }
        while (reader.NextResult());

        return sheets;
    }

    private sealed class SheetRow(int number, object?[] cells, IReadOnlyDictionary<string, int> columns)
    {
        public int Number => number;
        public object? this[string heading] => columns.TryGetValue(heading, out var at) && at < cells.Length ? cells[at] : null;
    }

    /// <summary>The rows under the headings, to the first without anything in the first column that is needed. Footnotes are below that. A row further down that has
    /// a code all the same is said to be unread.</summary>
    private static IEnumerable<SheetRow> Rows(List<object?[]> sheet, string name, List<string> unread, HashSet<string>? codes, params string[] needed)
    {
        for (var top = 0; top < Math.Min(sheet.Count, HeadingsWithin); top++)
        {
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < sheet[top].Length; i++)
            {
                if (Heading(sheet[top][i]) is { Length: > 0 } heading) columns.TryAdd(heading, i);
            }

            if (!columns.ContainsKey(needed[0])) continue;
            if (needed.FirstOrDefault(n => !columns.ContainsKey(n)) is { } missing) throw new ImportFileException($"The sheet \"{name}\" has no column called \"{missing}\".");
            var rows = sheet.Skip(top + 1).Select((cells, i) => new SheetRow(top + 2 + i, cells, columns)).ToList();
            var end = rows.FindIndex(row => Text(row[needed[0]]).Length == 0);
            if (end < 0) return rows;
            foreach (var row in rows.Skip(end))
            {
                if (Code(row[needed[0]]) is not { } code || !CanBeKept(code)) continue;
                unread.Add($"{name}, row {row.Number}");
                codes?.Add(code);
            }

            return rows.Take(end);
        }

        // An empty part has no headings.
        return sheet.Count <= 2 ? [] : throw new ImportFileException($"The sheet \"{name}\" has no column called \"{needed[0]}\".");
    }

    private static int Count(List<object?[]>? sheet, string first)
    {
        try
        {
            return sheet is null ? 0 : Rows(sheet, "", [], null, first).Count();
        }
        catch (ImportFileException)
        {
            return 0; // it isn't read, so how it is laid out is nothing to refuse over
        }
    }

    /// <summary>A heading without the footnote's mark: "Average Price(1)".</summary>
    private static string Heading(object? cell)
    {
        var text = Text(cell);
        return text is [.. var before, '(', >= '0' and <= '9', ')'] ? before.TrimEnd() : text;
    }

    /// <summary>The code without its market; null when it has none. The domestic sheets have Australian markets only, and not every security there ends in ".ASX".</summary>
    private static string? Code(object? cell)
    {
        var text = Text(cell).ToUpperInvariant();
        return text.LastIndexOf('.') is > 0 and var dot && text.Length - dot is >= 3 and <= 5 && text.AsSpan(dot + 1).IndexOfAnyExceptInRange('A', 'Z') < 0 ? text[..dot] : null;
    }

    /// <summary>A name that the report writes twice over is read once.</summary>
    internal static string Name(object? cell)
    {
        var text = Text(cell);
        var half = text.Length / 2;
        return text.Length % 2 == 1 && text[half] == ' ' && text.AsSpan(0, half).SequenceEqual(text.AsSpan(half + 1)) ? text[..half] : text;
    }

    private static string Text(object? cell) => cell switch
    {
        null => "",
        double number => Written(number) ?? "",
        _ => OneLine(Convert.ToString(cell, CultureInfo.InvariantCulture) ?? ""),
    };

    /// <summary>Without control or invisible characters, as a bank file's text is read.</summary>
    internal static string OneLine(string text) => string.Join(' ', string.Concat(text.Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format).Select(c => char.IsControl(c) ? ' ' : c))
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static DateOnly? Day(object? cell)
    {
        if (cell is DateTime time) return DateOnly.FromDateTime(time);
        return DateOnly.TryParseExact(Text(cell), ["d/M/yyyy", "d MMM yyyy", "d-MMM-yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }

    /// <summary>Whether a security here can have the code.</summary>
    private static bool CanBeKept(string code) => code.Length <= SecurityEntity.CodeMax && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');

    private static bool IsCount(long unitsE8) => unitsE8 is >= -Whole.MostUnits and <= Whole.MostUnits;

    private static long? Price(object? cell) => Number(cell, 6) is > 0 and <= Whole.MostPrice and var micros ? micros : null;
    private static long? Cents(object? cell) => Number(cell, 2);
    private static long? Abs(long? cents) => cents is { } some ? Math.Abs(some) : null;

    /// <summary>
    /// A whole number of the smallest part, to the nearest. Excel keeps a number in floating point, so it is read from its shortest text and never worked with as
    /// it is. Null for anything that isn't a number.
    /// </summary>
    internal static long? Number(object? cell, int places)
    {
        var text = cell switch
        {
            double number => Written(number),
            int number => number.ToString(CultureInfo.InvariantCulture),
            string typed => OneLine(typed).Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal),
            _ => null,
        };
        if (text is null) return null;
        var minus = text.StartsWith('-') || text is ['(', .., ')'];
        var digits = text.Trim('-', '(', ')');
        var point = digits.IndexOf('.');
        var (whole, part) = point < 0 ? (digits, "") : (digits[..point], digits[(point + 1)..]);
        if (whole.Length + part.Length == 0 || (whole + part).AsSpan().ContainsAnyExceptInRange('0', '9')) return null;
        var kept = part.PadRight(places, '0')[..places];
        if (!long.TryParse(whole + kept, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value == long.MaxValue) return null;
        if (part.Length > places && part[places] >= '5') value++;
        return minus ? -value : value;
    }

    /// <summary>The shortest text that is the same number, never with an exponent.</summary>
    private static string? Written(double number) =>
        double.IsFinite(number) && Math.Abs(number) < 1e15 ? number.ToString("0.###############", CultureInfo.InvariantCulture) : null;
}
