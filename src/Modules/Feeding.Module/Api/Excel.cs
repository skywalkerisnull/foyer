using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Feeding.Module.Api;

/// <summary>Excel workbooks. The library knows the format's parts and nothing of tables, dates or sums, which are here.</summary>
internal static partial class Excel
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string About = "About";
    private const string ZoneSaid = "Time zone";
    private const int LongestWords = 32_767; // of a cell

    /// <summary>In the order the workbook lists them, which is how a cell says which is its own.</summary>
    private enum Look : uint { Plain, Bold, Time, Day, Words, Left, TimeLeft, DayLeft, WordsLeft }

    /// <summary>A sheet for each, and one that says what they are. Its time zone is read when the file is brought in again.</summary>
    public static byte[] Write(IEnumerable<Table> tables, Span days, TimeZoneInfo zone, DateTime now, string? child = null)
    {
        using var to = new MemoryStream();
        using (var file = SpreadsheetDocument.Create(to, SpreadsheetDocumentType.Workbook))
        {
            var book = file.AddWorkbookPart();
            var sheets = new Sheets();
            book.Workbook = new Workbook(sheets);
            book.AddNewPart<WorkbookStylesPart>().Stylesheet = Looks();
            foreach (var table in tables)
            {
                var widths = table.Columns.Select((heading, c) => table.Rows.Any(r => r[c] is DateTime) ? 18 : Math.Clamp(table.Rows.Select(r => r[c]).OfType<string>().Append(heading).Max(w => w.Length) + 3, 12, 60));
                Add(table.Name, widths, [table.Columns.Select(c => To(c, Look.Bold)), .. table.Rows.Select(r => r.Select(v => To(v)))], headed: true);
            }

            (string Said, object? Of)[] about =
            [
                ("Taken out", LocalTimes.ToLocal(now, zone)), (ZoneSaid, zone.Id), ("First day", days == Span.All || days.First == Span.All.First ? "All" : days.First), ("Last day", days.Last == Span.All.Last ? "All" : days.Last),
                ("Units", "mL, kg, cm and °C"), ("Deleted records", "Not in this file"),
                .. child is null ? [] : new (string, object?)[] { ("Child", child) },
            ];
            Add(About, [20, 30], about.Select(a => (IEnumerable<Cell?>)[To(a.Said, Look.Bold), To(a.Of, Look.Left)]), headed: false);

            void Add(string name, IEnumerable<int> widths, IEnumerable<IEnumerable<Cell?>> rows, bool headed)
            {
                var part = book.AddNewPart<WorksheetPart>();
                sheets.AppendChild(new Sheet { Name = name, SheetId = (uint)sheets.ChildElements.Count + 1, Id = book.GetIdOfPart(part) });
                using var writer = OpenXmlWriter.Create(part);
                writer.WriteStartElement(new Worksheet());
                // The headings stay in sight.
                if (headed) writer.WriteElement(new SheetViews(new SheetView(new Pane { VerticalSplit = 1, TopLeftCell = "A2", ActivePane = PaneValues.BottomLeft, State = PaneStateValues.Frozen }) { WorkbookViewId = 0 }));
                writer.WriteElement(new Columns(widths.Select((w, c) => new Column { Min = (uint)c + 1, Max = (uint)c + 1, Width = w, CustomWidth = true })));
                writer.WriteStartElement(new SheetData());
                foreach (var (cells, r) in rows.Select((cells, r) => (cells, r + 1)))
                {
                    writer.WriteStartElement(new Row { RowIndex = (uint)r });
                    foreach (var (cell, c) in cells.Select((cell, c) => (cell, c)))
                    {
                        if (cell is null) continue;
                        cell.CellReference = $"{(char)('A' + c)}{r.ToString(CultureInfo.InvariantCulture)}";
                        writer.WriteElement(cell);
                    }

                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
                writer.WriteEndElement();
            }
        }

        return to.ToArray();
    }

    private static Stylesheet Looks()
    {
        static CellFormat Of(uint font = 0, uint shown = 0, bool words = false, bool left = false) => new()
        {
            FontId = font, FillId = 0, BorderId = 0, FormatId = 0, NumberFormatId = shown, ApplyNumberFormat = shown > 0, ApplyFont = font > 0, QuotePrefix = words, ApplyAlignment = left,
            Alignment = left ? new Alignment { Horizontal = HorizontalAlignmentValues.Left } : null,
        };
        const uint Time = 164, Day = 165; // the first that aren't Excel's own
        return new(
            new NumberingFormats(new NumberingFormat { NumberFormatId = Time, FormatCode = "dd/mm/yyyy hh:mm" }, new NumberingFormat { NumberFormatId = Day, FormatCode = "dd/mm/yyyy" }),
            new Fonts(new Font(new FontSize { Val = 11 }, new FontName { Val = "Calibri" }), new Font(new Bold(), new FontSize { Val = 11 }, new FontName { Val = "Calibri" })),
            new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }), new Fill(new PatternFill { PatternType = PatternValues.Gray125 })), // Excel wants both.
            new Borders(new Border(new LeftBorder(), new RightBorder(), new TopBorder(), new BottomBorder(), new DiagonalBorder())),
            new CellStyleFormats(new CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0 }),
            new CellFormats(Of(), Of(font: 1), Of(shown: Time), Of(shown: Day), Of(words: true), Of(left: true), Of(shown: Time, left: true), Of(shown: Day, left: true), Of(words: true, left: true)),
            new CellStyles(new CellStyle { Name = "Normal", FormatId = 0, BuiltinId = 0 }));
    }

    /// <summary>Never a sum. Words are marked as Excel itself marks what's typed after an apostrophe, if they'd otherwise be worked out as one once somebody edits the cell.</summary>
    private static Cell? To(object? value, Look look = Look.Plain)
    {
        var left = look == Look.Left;
        return value switch
        {
            null or "" => null,
            DateTime at => Number(at.ToOADate(), left ? Look.TimeLeft : Look.Time),
            DateOnly day => Number(day.ToDateTime(TimeOnly.MinValue).ToOADate(), left ? Look.DayLeft : Look.Day),
            int n => Number(n, look),
            double n => Number(n, look),
            string words => new() { DataType = CellValues.InlineString, StyleIndex = (uint)(words[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? left ? Look.WordsLeft : Look.Words : look), InlineString = new(new Text(Written(words)) { Space = SpaceProcessingModeValues.Preserve }) },
            _ => throw new ArgumentException($"A cell can't be a {value.GetType().Name}."),
        };

        static Cell Number(double n, Look look) => new() { StyleIndex = (uint)look, CellValue = new(n.ToString("R", CultureInfo.InvariantCulture)) };
    }

    /// <summary>What XML can't hold, or changes, goes as "_x0007_", and so what's already like that has its line marked.</summary>
    private static string Written(string words)
    {
        if (words.Length > LongestWords) words = words[..(char.IsHighSurrogate(words[LongestWords - 1]) ? LongestWords - 1 : LongestWords)];
        words = Marked().Replace(words, "_x005F_");
        var to = new StringBuilder(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            if (char.IsSurrogatePair(words, i < words.Length - 1 ? i : Math.Max(0, i - 1)) && char.IsHighSurrogate(words[i])) to.Append(words[i]).Append(words[++i]);
            else if (words[i] != '\r' && XmlConvert.IsXmlChar(words[i])) to.Append(words[i]);
            else to.Append(CultureInfo.InvariantCulture, $"_x{(int)words[i]:X4}_");
        }

        return to.ToString();
    }

    /// <summary>The other way.</summary>
    private static string Read(string words) => words.Contains("_x", StringComparison.Ordinal) ? Mark().Replace(words, m => ((char)ushort.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()) : words;

    [GeneratedRegex("_(?=x[0-9A-Fa-f]{4}_)")] private static partial Regex Marked();
    [GeneratedRegex("_x([0-9A-Fa-f]{4})_")] private static partial Regex Mark();
}
