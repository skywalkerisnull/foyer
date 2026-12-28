using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Feeding.Module.Api;

/// <summary>Workbooks somebody sends, which may be made to do harm.</summary>
internal static partial class Excel
{
    // What a sheet may be: a few years of a baby's records are a tenth of these.
    private const int MostParts = 300, MostUnpacked = 60 * 1024 * 1024, MostCells = 1_000_000, MostSpread = 100_000, MostColumns = 64, MostRows = 200_000, Longest = 32_767;

    /// <summary>Every sheet as words, and the time zone it says its times are in. Throws <see cref="InvalidDataException"/>, in words for a person, for what isn't a workbook or is made to be too much.</summary>
    public static (List<Grid> Sheets, string? Zone) Read(byte[] file)
    {
        Check(file);
        try
        {
            using var file_ = SpreadsheetDocument.Open(new MemoryStream(file), false);
            var book = file_.WorkbookPart ?? throw new InvalidDataException(Unreadable);
            // Its days are counted from another year, which would put every record four years early.
            if (Each<WorkbookProperties>(book).Any(p => p.Date1904?.Value == true)) throw new InvalidDataException(From1904);
            var (words, times) = (Shared(book.SharedStringTablePart), Times(book.WorkbookStylesPart));
            var sheets = new List<Grid>();
            string? zone = null;
            // Many can say they're the same part, which was looked through once.
            var read = new HashSet<string>();
            foreach (var sheet in Each<Sheet>(book))
            {
                // A chart may have a sheet to itself.
                if (sheet is not { Name.Value: { } name, Id.Value: { } id } || book.GetPartById(id) is not WorksheetPart part || !read.Add(part.Uri.OriginalString)) continue;
                var rows = Rows(part, words, times);
                if (name == About) zone = rows.Values.FirstOrDefault(r => r[0] == ZoneSaid)?[1];
                sheets.Add(new(name, [.. rows.Select(r => (r.Key, r.Value))]));
                if (sheets.Sum(s => s.Rows.Count) > MostRows) throw TooMuch();
            }

            return (sheets, zone);
        }
        catch (Exception e) when (e is not OutOfMemoryException && e.Message is not (From1904 or MuchToo))
        {
            throw new InvalidDataException(Unreadable, e);
        }
    }

    // One element at a time, never the whole of a part: as objects it takes ten times the room.
    private static IEnumerable<T> Each<T>(OpenXmlPart part) where T : OpenXmlElement
    {
        using var reader = OpenXmlReader.Create(part);
        while (reader.Read())
            if (reader.IsStartElement && reader.ElementType == typeof(T)) yield return (T)reader.LoadCurrentElement()!;
    }

    /// <summary>The words cells share, by number. How they're to be said aloud isn't part of them.</summary>
    private static List<string> Shared(SharedStringTablePart? part)
    {
        var all = new List<string>();
        if (part is null) return all;
        var words = new System.Text.StringBuilder();
        var aloud = false;
        using var reader = OpenXmlReader.Create(part);
        while (reader.Read())
        {
            if (reader.ElementType == typeof(PhoneticRun)) aloud = reader.IsStartElement;
            else if (reader.ElementType == typeof(Text) && reader.IsStartElement && !aloud) Add(words, reader.GetText());
            else if (reader.ElementType == typeof(SharedStringItem) && reader.IsEndElement)
            {
                all.Add(Read(words.ToString()));
                words.Clear();
            }
        }

        return all;
    }

    /// <summary>Which of the looks a cell can have are of a time: a date is a number, and only how it's shown says that it's one.</summary>
    private static List<bool> Times(WorkbookStylesPart? part)
    {
        var (own, looks, inside) = (new Dictionary<uint, bool>(), new List<bool>(), false);
        if (part is null) return looks;
        using var reader = OpenXmlReader.Create(part);
        while (reader.Read())
        {
            if (reader.ElementType == typeof(CellFormats)) inside = reader.IsStartElement;
            else if (!reader.IsStartElement) continue;
            else if (reader.ElementType == typeof(NumberingFormat) && uint.TryParse(Said(reader, "numFmtId"), out var id)) own[id] = IsTime(Said(reader, "formatCode") ?? "");
            else if (reader.ElementType == typeof(CellFormat) && inside) looks.Add(uint.TryParse(Said(reader, "numFmtId"), out var shown) && (own.TryGetValue(shown, out var is_) ? is_ : shown is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58));
        }

        return looks;
    }

    // Excel's own most.
    private const int MostLook = 255;

    /// <summary>As much as Excel puts in a cell, though it's in many pieces.</summary>
    private static void Add(System.Text.StringBuilder words, string more)
    {
        if (words.Length + more.Length > Longest) throw TooMuch();
        words.Append(more);
    }

    /// <summary>"dd/mm/yyyy" is, and "0.0 \"days\"" and "[Red]0" aren't.</summary>
    private static bool IsTime(string format) => format.Length <= MostLook && NotFormat().Replace(format, "").Split(';')[0].AsSpan().IndexOfAny("dmyhsDMYHS") >= 0;

    [GeneratedRegex("""
        "[^"]*"|\\.|_.|\*.|\[(?![hms]+\])[^\]]*\]
        """, RegexOptions.IgnoreCase, 1000)] private static partial Regex NotFormat();

    private static string? Said(OpenXmlReader reader, string name)
    {
        foreach (var one in reader.Attributes) if (one.LocalName == name) return one.Value;
        return null;
    }

    /// <summary>Only the cells there are, however far apart.</summary>
    private static SortedDictionary<int, string[]> Rows(WorksheetPart part, List<string> shared, List<bool> times)
    {
        var rows = new SortedDictionary<int, string[]>();
        var (row, column, kind, look, value) = (0, 0, "", 0, "");
        var words = new System.Text.StringBuilder();
        using var reader = OpenXmlReader.Create(part);
        while (reader.Read())
        {
            if (reader.IsStartElement)
            {
                if (reader.ElementType == typeof(Row)) (row, column) = (int.TryParse(Said(reader, "r"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : row + 1, 0);
                else if (reader.ElementType == typeof(Cell))
                {
                    // One that doesn't say where it is comes after the last.
                    column = Said(reader, "r") is { } at ? Column(at) : column + 1;
                    (kind, look, value) = (Said(reader, "t") ?? "n", int.TryParse(Said(reader, "s"), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0, "");
                    words.Clear();
                }
                else if (reader.ElementType == typeof(CellValue)) value = reader.GetText();
                else if (reader.ElementType == typeof(Text)) Add(words, reader.GetText());
            }

            if (!reader.IsEndElement || reader.ElementType != typeof(Cell) || column is < 1 or > MostColumns) continue;
            var said = kind switch
            {
                "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < shared.Count ? shared[n] : "",
                "inlineStr" => Read(words.ToString()),
                "str" => Read(value),
                "b" => value == "1" ? "Yes" : "No",
                "e" => "",
                "d" => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? Say(day) : value,
                _ => Figure(value, look < times.Count && times[look]),
            };
            if (said.Length == 0) continue;
            if (!rows.TryGetValue(row, out var cells))
            {
                if (rows.Count == MostRows) throw TooMuch();
                rows[row] = cells = [.. Enumerable.Repeat("", MostColumns)];
            }

            cells[column - 1] = said;
        }

        return rows;
    }

    private static int Column(string at) => (int)Math.Min(at.TakeWhile(char.IsAsciiLetterUpper).Aggregate(0L, (n, c) => Math.Min(n * 26 + (c - 'A' + 1), int.MaxValue)), int.MaxValue);

    private static string Figure(string value, bool time)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return value.Trim();
        // As far as Excel's own days go.
        return time && n is >= 0 and < 2_958_466 ? Say(DateTime.FromOADate(n)) : n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>To the second: its fractions of a day are never quite one.</summary>
    private static string Say(DateTime at) => at.AddMilliseconds(500).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// Unpacks and looks through all of it, keeping nothing, before anything else reads it: a small file can hold a great deal, or say that one cell is a million.
    /// </summary>
    private static void Check(byte[] file)
    {
        var (unpacked, cells, spread) = (0L, 0, 0L);
        var buffer = new byte[81920];
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            if (zip.Entries.Count > MostParts) throw TooMuch();
            foreach (var part in zip.Entries)
            {
                // Counted as it comes out: the size a file gives for itself may be a lie.
                var marked = false;
                using (var data = part.Open())
                {
                    var begun = false;
                    for (int n; (n = data.Read(buffer)) > 0;)
                    {
                        // By what's in it: a sheet may be called anything. White space may come first, and what says how it's written.
                        if (!begun && buffer.AsSpan(0, n).IndexOfAnyExcept(Blank) is >= 0 and var at) (begun, marked) = (true, buffer[at] == '<');
                        if ((unpacked += n) > MostUnpacked) throw TooMuch();
                    }
                }

                if (!marked) continue;
                using var again = part.Open();
                using var xml = XmlReader.Create(again, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                while (Next(xml, part.FullName))
                {
                    if (xml.HasValue && xml.Value.Length > Longest) throw TooMuch();
                    if (xml.NodeType != XmlNodeType.Element) continue;
                    while (xml.MoveToNextAttribute()) if (xml.Value.Length > Longest) throw TooMuch();
                    xml.MoveToElement();
                    if (xml.LocalName == "c" && ++cells > MostCells) throw TooMuch();
                    if (xml.LocalName is "mergeCell" or "hyperlink" or "f" && xml.GetAttribute("ref") is { } over && (spread += Size(over)) > MostSpread) throw TooMuch();
                }
            }
        }
        catch (Exception e) when (e.Message != MuchToo && e is (InvalidDataException or XmlException or NotSupportedException or IOException))
        {
            throw new InvalidDataException(Unreadable, e);
        }
    }

    /// <summary>Notes on cells are drawn in what Excel itself doesn't always write as proper XML. No more is asked of those than how far they can be read.</summary>
    private static bool Next(XmlReader xml, string part)
    {
        try
        {
            return xml.Read();
        }
        catch (XmlException) when (part.EndsWith(".vml", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
    }

    private static readonly System.Buffers.SearchValues<byte> Blank = System.Buffers.SearchValues.Create([0xEF, 0xBB, 0xBF, 0xFE, 0xFF, 0x00, 0x09, 0x0A, 0x0D, 0x20]);
    private const string From1904 = "That Excel file counts its days from 1904. Turn that off in Excel's options, check the dates, and save it again.";
    private const string Unreadable = "That Excel file can't be read. Open it, save it again as .xlsx, and choose that.", MuchToo = "There's too much in that Excel file to be a baby's records.";
    private static InvalidDataException TooMuch() => new(MuchToo);

    /// <summary>How many cells "A1:XFD1048576" is.</summary>
    private static long Size(string over)
    {
        if (Corners().Match(over) is not { Success: true } m) return 1;
        return Math.Abs(Number(m.Groups[3].Value) - Number(m.Groups[1].Value) + 1) * Math.Abs(long.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) - long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + 1);

        static long Number(string column) => column.Aggregate(0L, (n, c) => n * 26 + (c - 'A' + 1));
    }

    [GeneratedRegex(@"^\$?([A-Z]{1,3})\$?(\d{1,7}):\$?([A-Z]{1,3})\$?(\d{1,7})$")] private static partial Regex Corners();
}

/// <summary>A sheet or a CSV file, as words. Rows have the numbers a spreadsheet gives them.</summary>
internal sealed record Grid(string Name, IReadOnlyList<(int Number, string[] Cells)> Rows);
