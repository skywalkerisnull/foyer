using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Prospera.Server.Excel;

/// <summary>
/// Writes an Excel workbook (.xlsx) in memory. docs/superpowers/specs/2026-12-26-excel-export-design.md shows how to use it, and
/// ADR-0003 says why it is our own.
/// </summary>
internal sealed partial class Workbook
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string PartType = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

    /// <summary>The most characters Excel keeps in a cell, and in a sheet's name.</summary>
    private const int LongestText = 32_767, LongestName = 31;

    /// <summary>With more lines than this above the table, keeping its headings in view would leave no room for the rows.</summary>
    private const int MostFrozen = 8;

    /// <summary>Excel's day 1 is 1 January 1900, but it thinks 1900 was a leap year. From March on, days count from here.</summary>
    private static readonly int DayZero = new DateOnly(1899, 12, 30).DayNumber;
    private static readonly int FirstDay = new DateOnly(1900, 3, 1).DayNumber;

    // The places of the formats in the cellXfs that WriteStyles writes. A total's is TotalStyle after the plain one's.
    private const int TitleStyle = 9, NoteStyle = 10, HeaderStyle = 11, LabelStyle = 12, TotalStyle = 13;

    private readonly List<Sheet> sheets = [];

    /// <summary>Its sheets, in order.</summary>
    public IReadOnlyList<Sheet> Sheets => sheets;

    /// <summary>Adds a sheet with one table, or without columns, only notes and facts.</summary>
    /// <param name="name">What to call it. Characters Excel doesn't allow become spaces, it is cut to 31, and a number is added when
    /// another sheet has the name: <see cref="Sheet.Name"/> is what it got.</param>
    /// <param name="title">The first line, in larger type.</param>
    /// <param name="notes">A line each, under the title.</param>
    /// <param name="columns">The table's columns, in order.</param>
    public Sheet AddSheet(string name, string title, IEnumerable<string> notes, params IEnumerable<Column> columns)
    {
        var sheet = new Sheet(FreeName(name), title, notes, columns);
        sheets.Add(sheet);
        return sheet;
    }

    /// <summary>The finished file, from its start. Nothing is written to disk.</summary>
    public MemoryStream ToStream()
    {
        if (sheets.Count == 0) throw new InvalidOperationException("A workbook needs a sheet.");
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "[Content_Types].xml", WriteContentTypes);
            Write(zip, "_rels/.rels", w => WriteRelationships(w, [("officeDocument", "xl/workbook.xml")]));
            Write(zip, "xl/workbook.xml", WriteWorkbook);
            Write(zip, "xl/_rels/workbook.xml.rels", w => WriteRelationships(w, [.. sheets.Select((_, i) => ("worksheet", $"worksheets/sheet{i + 1}.xml")), ("styles", "styles.xml")]));
            Write(zip, "xl/styles.xml", WriteStyles);
            foreach (var (i, sheet) in sheets.Index()) Write(zip, $"xl/worksheets/sheet{i + 1}.xml", w => WriteSheet(w, sheet, isFirst: i == 0));
        }

        stream.Position = 0;
        return stream;
    }

    /// <summary>A column's letters from its place: 0 is A, 26 is AA.</summary>
    internal static string Letters(int column)
    {
        var letters = "";
        for (var left = column + 1; left > 0; left = (left - 1) / 26) letters = (char)('A' + (left - 1) % 26) + letters;
        return letters;
    }

    /// <summary>A sheet's name as formulas write it.</summary>
    internal static string Quoted(string name) => $"'{name.Replace("'", "''", StringComparison.Ordinal)}'";

    private string FreeName(string wanted)
    {
        var name = Cut(NotInNames().Replace(Clean(wanted), " "), LongestName).Trim(' ', '\'');
        // Excel keeps History for itself.
        if (name.Length == 0 || name.Equals("History", StringComparison.OrdinalIgnoreCase)) name = $"Sheet {name}".Trim();
        var free = name;
        for (var number = 2; sheets.Any(s => s.Name.Equals(free, StringComparison.OrdinalIgnoreCase)); number++)
        {
            var ending = string.Create(CultureInfo.InvariantCulture, $" ({number})");
            free = Cut(name, LongestName - ending.Length).TrimEnd() + ending;
        }

        return free;
    }

    /// <summary>Text without what XML can't hold, and with what Excel would read as an escaped character written so that it doesn't.</summary>
    private static string Clean(string text)
    {
        var kept = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], text[i])) kept.Append(text[i]).Append(text[++i]);
            else if (text[i] == '\r') kept.Append(i + 1 < text.Length && text[i + 1] == '\n' ? "" : "\n");
            else if (XmlConvert.IsXmlChar(text[i])) kept.Append(text[i]);
        }

        return kept.ToString();
    }

    private static string Cut(string text, int longest) =>
        text.Length <= longest ? text : text[..(char.IsHighSurrogate(text[longest - 1]) ? longest - 1 : longest)];

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A whole number of units as a decimal, digit by digit: 123456 cents are 1234.56.</summary>
    private static string Shifted(long units, int places)
    {
        var digits = (units < 0 ? (ulong)-(units + 1) + 1 : (ulong)units).ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        return $"{(units < 0 ? "-" : "")}{digits[..^places]}.{digits[^places..]}";
    }

    private static void Write(ZipArchive zip, string path, Action<XmlWriter> content)
    {
        using var part = zip.CreateEntry(path, CompressionLevel.Fastest).Open();
        using var writer = XmlWriter.Create(part, new() { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.None });
        writer.WriteStartDocument(standalone: true);
        content(writer);
    }

    private static void Element(XmlWriter w, string name, params (string Name, string Value)[] attributes)
    {
        Start(w, name, attributes);
        w.WriteEndElement();
    }

    private static void Start(XmlWriter w, string name, params (string Name, string Value)[] attributes)
    {
        w.WriteStartElement(name, Main);
        foreach (var (attribute, value) in attributes) w.WriteAttributeString(attribute, value);
    }

    private void WriteContentTypes(XmlWriter w)
    {
        w.WriteStartElement("Types", ContentTypes);
        Part("Default", "Extension", "rels", "application/vnd.openxmlformats-package.relationships+xml");
        Part("Default", "Extension", "xml", "application/xml");
        Part("Override", "PartName", "/xl/workbook.xml", PartType + "sheet.main+xml");
        Part("Override", "PartName", "/xl/styles.xml", PartType + "styles+xml");
        for (var i = 1; i <= sheets.Count; i++) Part("Override", "PartName", $"/xl/worksheets/sheet{i}.xml", PartType + "worksheet+xml");
        w.WriteEndElement();

        void Part(string element, string key, string value, string type)
        {
            w.WriteStartElement(element, ContentTypes);
            w.WriteAttributeString(key, value);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }
    }

    private static void WriteRelationships(XmlWriter w, IReadOnlyList<(string Type, string Target)> targets)
    {
        w.WriteStartElement("Relationships", PackageRelationships);
        foreach (var (i, (type, target)) in targets.Index())
        {
            w.WriteStartElement("Relationship", PackageRelationships);
            w.WriteAttributeString("Id", $"rId{i + 1}");
            w.WriteAttributeString("Type", $"{Relationships}/{type}");
            w.WriteAttributeString("Target", target);
            w.WriteEndElement();
        }

        w.WriteEndElement();
    }

    private void WriteWorkbook(XmlWriter w)
    {
        Start(w, "workbook");
        Start(w, "bookViews");
        Element(w, "workbookView", ("activeTab", "0"));
        w.WriteEndElement();
        Start(w, "sheets");
        foreach (var (i, sheet) in sheets.Index())
        {
            Start(w, "sheet", ("name", sheet.Name), ("sheetId", $"{i + 1}"));
            w.WriteAttributeString("r", "id", Relationships, $"rId{i + 1}");
            w.WriteEndElement();
        }

        w.WriteEndElement();
        if (sheets.Any(s => s.Columns.Count > 0))
        {
            Start(w, "definedNames");
            foreach (var (i, sheet) in sheets.Index().Where(s => s.Item.Columns.Count > 0))
            {
                Start(w, "definedName", ("name", "_xlnm._FilterDatabase"), ("localSheetId", $"{i}"), ("hidden", "1"));
                w.WriteString(sheet.FromElsewhere($"$A${sheet.HeaderRow}:${Letters(sheet.Columns.Count - 1)}${sheet.HeaderRow + sheet.Rows.Count}"));
                w.WriteEndElement();
                // The headings again on each printed page.
                Start(w, "definedName", ("name", "_xlnm.Print_Titles"), ("localSheetId", $"{i}"));
                w.WriteString(sheet.FromElsewhere($"${sheet.HeaderRow}:${sheet.HeaderRow}"));
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        Element(w, "calcPr", ("calcId", "191029"), ("fullCalcOnLoad", "1"));
        w.WriteEndElement();
    }

    /// <summary>Every format, in the order of <see cref="CellKind"/>, then the four others, then the same kinds for a total. No colours.</summary>
    private static void WriteStyles(XmlWriter w)
    {
        // 49 is Excel's own text format: what is in such a cell stays text when it is edited, too.
        string[] formats = ["0", "49", "164", "165", "3", "10", "166", "167", "168"];
        Start(w, "styleSheet");
        Start(w, "numFmts", ("count", "5"));
        Element(w, "numFmt", ("numFmtId", "164"), ("formatCode", "\"$\"#,##0.00;-\"$\"#,##0.00"));
        Element(w, "numFmt", ("numFmtId", "165"), ("formatCode", "d mmm yyyy"));
        Element(w, "numFmt", ("numFmtId", "166"), ("formatCode", "\"$\"#,##0.0000;-\"$\"#,##0.0000"));
        Element(w, "numFmt", ("numFmtId", "167"), ("formatCode", "#,##0.00######"));
        Element(w, "numFmt", ("numFmtId", "168"), ("formatCode", "\"$\"#,##0.00####"));
        w.WriteEndElement();

        Start(w, "fonts", ("count", "3"));
        foreach (var (size, bold) in new[] { ("11", false), ("11", true), ("14", true) })
        {
            Start(w, "font");
            if (bold) Element(w, "b");
            Element(w, "sz", ("val", size));
            Element(w, "name", ("val", "Calibri"));
            Element(w, "family", ("val", "2"));
            w.WriteEndElement();
        }

        w.WriteEndElement();
        // Excel expects these two fills, whatever is used.
        Start(w, "fills", ("count", "2"));
        foreach (var pattern in new[] { "none", "gray125" })
        {
            Start(w, "fill");
            Element(w, "patternFill", ("patternType", pattern));
            w.WriteEndElement();
        }

        w.WriteEndElement();
        Start(w, "borders", ("count", "3"));
        foreach (var line in new[] { "", "bottom", "top" })
        {
            Start(w, "border");
            foreach (var side in new[] { "left", "right", "top", "bottom", "diagonal" }) Element(w, side, side == line ? [("style", "thin")] : []);
            w.WriteEndElement();
        }

        w.WriteEndElement();
        Start(w, "cellStyleXfs", ("count", "1"));
        Element(w, "xf", ("numFmtId", "0"), ("fontId", "0"), ("fillId", "0"), ("borderId", "0"));
        w.WriteEndElement();

        Start(w, "cellXfs", ("count", Number(TotalStyle + formats.Length)));
        foreach (var format in formats) Format(format, "0", "0");
        Format("49", "2", "0"); // TitleStyle
        Format("49", "0", "0"); // NoteStyle
        Format("49", "1", "1", wrap: true); // HeaderStyle
        Format("49", "1", "0"); // LabelStyle
        foreach (var format in formats) Format(format, "1", "2");
        w.WriteEndElement();
        Start(w, "cellStyles", ("count", "1"));
        Element(w, "cellStyle", ("name", "Normal"), ("xfId", "0"), ("builtinId", "0"));
        w.WriteEndElement();
        w.WriteEndElement();

        void Format(string number, string font, string border, bool wrap = false)
        {
            Start(w, "xf", ("numFmtId", number), ("fontId", font), ("fillId", "0"), ("borderId", border), ("xfId", "0"), ("applyNumberFormat", "1"), ("applyFont", "1"), ("applyBorder", "1"));
            if (wrap)
            {
                w.WriteAttributeString("applyAlignment", "1");
                Element(w, "alignment", ("vertical", "bottom"), ("wrapText", "1"));
            }

            w.WriteEndElement();
        }
    }

    private static void WriteSheet(XmlWriter w, Sheet sheet, bool isFirst)
    {
        var (header, hasTable) = (sheet.HeaderRow, sheet.Columns.Count > 0);
        Start(w, "worksheet");
        Start(w, "sheetPr");
        Element(w, "pageSetUpPr", ("fitToPage", "1"));
        w.WriteEndElement();

        Start(w, "sheetViews");
        Start(w, "sheetView", isFirst ? [("tabSelected", "1"), ("workbookViewId", "0")] : [("workbookViewId", "0")]);
        if (hasTable && header <= MostFrozen)
        {
            Element(w, "pane", ("ySplit", Number(header)), ("topLeftCell", $"A{header + 1}"), ("activePane", "bottomLeft"), ("state", "frozen"));
            Element(w, "selection", ("pane", "bottomLeft"), ("activeCell", $"A{header + 1}"), ("sqref", $"A{header + 1}"));
        }

        w.WriteEndElement();
        w.WriteEndElement();
        Element(w, "sheetFormatPr", ("defaultRowHeight", "15"));

        var widths = Widths(sheet);
        if (widths.Length > 0)
        {
            Start(w, "cols");
            foreach (var (i, width) in widths.Index()) Element(w, "col", ("min", Number(i + 1)), ("max", Number(i + 1)), ("width", Number(width)), ("customWidth", "1"));
            w.WriteEndElement();
        }

        Start(w, "sheetData");
        WriteRow(w, 1, [(Cell.Text(sheet.Title), TitleStyle)]);
        var row = 2;
        foreach (var note in sheet.Notes) WriteRow(w, row++, [(Cell.Text(note), NoteStyle)]);
        foreach (var (label, value) in sheet.Facts) WriteRow(w, row++, [(Cell.Text(label), LabelStyle), (value, (int)value.Kind)]);
        if (hasTable)
        {
            WriteRow(w, row++, sheet.Columns.Select(c => (Cell.Text(c.Header), HeaderStyle)));
            foreach (var cells in sheet.Rows) WriteRow(w, row++, cells.Select(c => (c, (int)c.Kind)));
            if (sheet.Totals is { } totals) WriteRow(w, row, totals.Select(c => (c, TotalStyle + (int)c.Kind)));
        }

        w.WriteEndElement();
        if (hasTable) Element(w, "autoFilter", ("ref", $"A{header}:{Letters(sheet.Columns.Count - 1)}{header + sheet.Rows.Count}"));
        Element(w, "pageSetup", ("paperSize", "9"), ("orientation", "landscape"), ("fitToHeight", "0"));
        w.WriteEndElement();
    }

    private static void WriteRow(XmlWriter w, int row, IEnumerable<(Cell Cell, int Style)> cells)
    {
        Start(w, "row", ("r", Number(row)));
        foreach (var (i, (cell, style)) in cells.Index())
        {
            if (cell.Kind == CellKind.Blank && style < TotalStyle) continue;
            WriteCell(w, $"{Letters(i)}{row}", cell, style);
        }

        w.WriteEndElement();
    }

    private static void WriteCell(XmlWriter w, string address, Cell cell, int style)
    {
        // A day before Excel's calendar can only be written out.
        var words = cell.Kind switch
        {
            CellKind.Text => Cut(Clean(cell.Words!), LongestText),
            CellKind.Date when cell.Value < FirstDay => DateOnly.FromDayNumber((int)cell.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            _ => null,
        };
        Start(w, "c", ("r", address), ("s", Number(style)));
        if (words is not null)
        {
            var escaped = LooksEscaped().Replace(words, "_x005F_");
            w.WriteAttributeString("t", cell.Expression is null ? "inlineStr" : "str");
            if (cell.Expression is null)
            {
                Start(w, "is");
                Start(w, "t");
                w.WriteAttributeString("xml", "space", null, "preserve");
                w.WriteString(escaped);
                w.WriteEndElement();
                w.WriteEndElement();
            }
            else
            {
                w.WriteElementString("f", Main, cell.Expression);
                w.WriteElementString("v", Main, escaped);
            }
        }
        else if (cell.Kind != CellKind.Blank)
        {
            if (cell.Expression is not null) w.WriteElementString("f", Main, cell.Expression);
            w.WriteElementString("v", Main, cell.Kind switch
            {
                CellKind.Money => Shifted(cell.Value, 2),
                CellKind.Units => Shifted(cell.Value, 8),
                CellKind.Price => Shifted(cell.Value, 6),
                // As many digits as a spreadsheet keeps.
                CellKind.Rate or CellKind.Exact => decimal.Round((decimal)cell.Value / cell.Divisor, 15).ToString("0.0000###########", CultureInfo.InvariantCulture),
                CellKind.Date => Number(cell.Value - DayZero),
                _ => Number(cell.Value),
            });
        }

        w.WriteEndElement();
    }

    /// <summary>A width for each column, in characters: what is in it, within reason. The title and notes run over the next columns.</summary>
    private static int[] Widths(Sheet sheet)
    {
        const int least = 10, most = 50, filterArrow = 3;
        var widths = new int[Math.Max(sheet.Columns.Count, sheet.Facts.Count > 0 ? 2 : 0)];
        // A long heading goes on two lines.
        foreach (var (i, column) in sheet.Columns.Index()) widths[i] = Math.Max(column.Header.Split(' ').Max(p => p.Length), column.Header.Length / 2) + filterArrow;
        foreach (var (label, value) in sheet.Facts) Fit([Cell.Text(label), value]);
        foreach (var row in sheet.Rows) Fit(row);
        if (sheet.Totals is { } totals) Fit(totals);
        return [.. widths.Select(w => Math.Clamp(w + 1, least, most))];

        void Fit(Cell[] cells)
        {
            for (var i = 0; i < cells.Length; i++) widths[i] = Math.Max(widths[i], Length(cells[i]) + 1);
        }

        static int Length(Cell cell)
        {
            if (cell.Kind == CellKind.Text) return cell.Words!.Length;
            var digits = Number(cell.Value).Length;
            return cell.Kind switch
            {
                CellKind.Blank => 0,
                CellKind.Date => 11,
                CellKind.Money => digits + 2 + digits / 3, // "$", "." and commas
                CellKind.Rate => 7,
                CellKind.Exact => Number(cell.Value / cell.Divisor).Length * 4 / 3 + 6,
                CellKind.Units or CellKind.Price => Number(cell.Value / cell.Divisor).Length * 4 / 3 + 10,
                _ => digits + 2,
            };
        }
    }

    [GeneratedRegex(@"[\[\]:*?/\\\t\n]")]
    private static partial Regex NotInNames();

    [GeneratedRegex("_(?=x[0-9A-Fa-f]{4}_)")]
    private static partial Regex LooksEscaped();
}
