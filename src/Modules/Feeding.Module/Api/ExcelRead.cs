using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using OfficeOpenXml;

namespace Feeding.Module.Api;

/// <summary>Workbooks somebody sends, which may be made to do harm.</summary>
internal static partial class Excel
{
    // What a sheet may be: a few years of a baby's records are a tenth of these.
    private const int MostParts = 300, MostUnpacked = 60 * 1024 * 1024, MostCells = 1_000_000, MostSpread = 100_000, MostColumns = 64;

    /// <summary>Every sheet as words, and the time zone it says its times are in. Throws <see cref="InvalidDataException"/>, in words for a person, for what isn't a workbook or is made to be too much.</summary>
    public static (List<Grid> Sheets, string? Zone) Read(byte[] file)
    {
        Check(file);
        try
        {
            using var book = new ExcelPackage(new MemoryStream(file));
            // Its days are counted from another year, which would put every record four years early.
            if (book.Workbook.Date1904) throw new InvalidDataException(From1904);
            var sheets = new List<Grid>();
            string? zone = null;
            foreach (var sheet in book.Workbook.Worksheets)
            {
                var rows = new SortedDictionary<int, string[]>();
                // Only the cells there are, however far apart.
                if (sheet.Dimension is not null)
                {
                    foreach (var cell in sheet.Cells)
                    {
                        if (cell.Start.Column > MostColumns || Say(cell.Value) is not { Length: > 0 } words) continue;
                        if (!rows.TryGetValue(cell.Start.Row, out var row)) rows[cell.Start.Row] = row = [.. Enumerable.Repeat("", MostColumns)];
                        row[cell.Start.Column - 1] = words;
                    }
                }

                if (sheet.Name == About) zone = rows.Values.FirstOrDefault(r => r[0] == ZoneSaid)?[1];
                sheets.Add(new(sheet.Name, [.. rows.Select(r => (r.Key, r.Value))]));
            }

            return (sheets, zone);
        }
        catch (Exception e) when (e is not OutOfMemoryException && e.Message != From1904)
        {
            throw new InvalidDataException(Unreadable, e);
        }
    }

    private static string Say(object? value) => value switch
    {
        null or ExcelErrorValue => "",
        DateTime at => at.AddMilliseconds(500).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable n => n.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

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
                    var first = true;
                    for (int n; (n = data.Read(buffer)) > 0; first = false)
                    {
                        // By what's in it: a sheet may be called anything.
                        if (first) marked = buffer.AsSpan(0, Math.Min(n, 16)).Contains((byte)'<');
                        if ((unpacked += n) > MostUnpacked) throw TooMuch();
                    }
                }

                if (!marked) continue;
                using var again = part.Open();
                using var xml = XmlReader.Create(again, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                while (Next(xml, part.FullName))
                {
                    if (xml.NodeType != XmlNodeType.Element) continue;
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
