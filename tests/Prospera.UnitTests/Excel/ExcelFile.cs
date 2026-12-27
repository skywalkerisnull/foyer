using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Prospera.Tests.Excel;

/// <summary>Reads back a workbook that Prospera wrote, by the file format's own rules and not the writer's code. Both test projects use it.</summary>
internal sealed partial class ExcelFile
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private readonly List<ExcelSheet> sheets = [];

    public ExcelFile(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        XDocument Part(string path)
        {
            using var stream = (zip.GetEntry(path) ?? throw new InvalidDataException($"There is no {path}.")).Open();
            return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        }

        // Every part says what it is, and every relationship leads to a part.
        var types = Part("[Content_Types].xml").Root!.Elements().ToList();
        foreach (var entry in zip.Entries.Where(e => e.FullName != "[Content_Types].xml"))
        {
            if (!types.Any(t => (string?)t.Attribute("PartName") == "/" + entry.FullName || entry.FullName.EndsWith("." + t.Attribute("Extension")?.Value, StringComparison.Ordinal)))
            {
                throw new InvalidDataException($"{entry.FullName} has no content type.");
            }
        }

        var links = Part("xl/_rels/workbook.xml.rels").Root!.Elements().ToDictionary(r => r.Attribute("Id")!.Value, r => "xl/" + r.Attribute("Target")!.Value);
        var styles = Part("xl/styles.xml").Root!;
        var custom = styles.Element(Main + "numFmts")!.Elements().ToDictionary(f => f.Attribute("numFmtId")!.Value, f => f.Attribute("formatCode")!.Value);
        var fonts = styles.Element(Main + "fonts")!.Elements().ToList();
        var formats = styles.Element(Main + "cellXfs")!.Elements().Select(x =>
        {
            var id = x.Attribute("numFmtId")!.Value;
            return (Format: custom.GetValueOrDefault(id, id), Bold: fonts[(int)x.Attribute("fontId")!].Element(Main + "b") is not null);
        }).ToList();
        Workbook = Part("xl/workbook.xml").Root!;
        foreach (var sheet in Workbook.Element(Main + "sheets")!.Elements())
        {
            sheets.Add(new(sheet.Attribute("name")!.Value, Part(links[sheet.Attribute(Rel + "id")!.Value]).Root!, formats));
        }
    }

    public XElement Workbook { get; }
    public IReadOnlyList<string> Names => [.. sheets.Select(s => s.Name)];
    public ExcelSheet this[string name] => sheets.Single(s => s.Name == name);

    /// <summary>One sheet's cells by address, with its table as rows of cells by heading.</summary>
    internal sealed partial class ExcelSheet
    {
        private readonly Dictionary<string, ExcelCell> cells = [];

        public ExcelSheet(string name, XElement xml, IReadOnlyList<(string Format, bool Bold)> formats)
        {
            (Name, Xml) = (name, xml);
            foreach (var cell in xml.Descendants(Main + "c"))
            {
                var (format, bold) = formats[(int)cell.Attribute("s")!];
                var type = cell.Attribute("t")?.Value;
                var value = type == "inlineStr" ? cell.Element(Main + "is")!.Element(Main + "t")!.Value : cell.Element(Main + "v")?.Value;
                cells.Add(cell.Attribute("r")!.Value, new(value ?? "", type is "inlineStr" or "str", cell.Element(Main + "f")?.Value, format, bold));
            }

            Filter = xml.Element(Main + "autoFilter")?.Attribute("ref")?.Value;
            if (Filter is null) return;
            var ends = Address().Matches(Filter);
            HeaderRow = int.Parse(ends[0].Groups[2].Value, CultureInfo.InvariantCulture);
            var last = int.Parse(ends[1].Groups[2].Value, CultureInfo.InvariantCulture);
            var headings = cells.Where(c => Address().Match(c.Key).Groups[2].Value == HeaderRow.ToString(CultureInfo.InvariantCulture))
                .Select(c => (Letters: Address().Match(c.Key).Groups[1].Value, c.Value.Text)).ToList();
            Headings = [.. headings.Select(h => h.Text)];
            Rows = [.. Enumerable.Range(HeaderRow + 1, last - HeaderRow).Select(row => new ExcelRow(headings.Select(h => (h.Text, this[$"{h.Letters}{row}"])).ToList()))];
            Totals = new(headings.Select(h => (h.Text, this[$"{h.Letters}{last + 1}"])).ToList());
        }

        public string Name { get; }
        public XElement Xml { get; }
        /// <summary>The cells the filter covers: the table with its headings, without its totals.</summary>
        public string? Filter { get; }
        public int HeaderRow { get; }
        public IReadOnlyList<string> Headings { get; } = [];
        public IReadOnlyList<ExcelRow> Rows { get; } = [];
        /// <summary>The row under the table.</summary>
        public ExcelRow Totals { get; } = new([]);
        /// <summary>An empty cell when there is none.</summary>
        public ExcelCell this[string address] => cells.GetValueOrDefault(address, new("", false, null, "", false));
        /// <summary>Everything above the table, a line each.</summary>
        public string Notes => string.Join('\n', Enumerable.Range(1, HeaderRow == 0 ? cells.Count : HeaderRow - 1).Select(r => this[$"A{r}"].Text));
    }

    internal sealed class ExcelRow(IReadOnlyList<(string Heading, ExcelCell Cell)> cells)
    {
        public ExcelCell this[string heading] => cells.First(c => c.Heading == heading).Cell;
    }

    /// <param name="Text">What it holds, as the file has it.</param>
    /// <param name="IsText">Whether that is text and not a number.</param>
    /// <param name="Formula">Its formula, or null.</param>
    /// <param name="Format">Its number format's code, or the number of a built-in one.</param>
    /// <param name="Bold">Whether it is in bold.</param>
    internal sealed record ExcelCell(string Text, bool IsText, string? Formula, string Format, bool Bold)
    {
        /// <summary>The cents of an amount in dollars, which has at most two decimals. Null when the cell is empty.</summary>
        public long? Cents
        {
            get
            {
                if (Text.Length == 0) return null;
                if (IsText || !Format.Contains('$', StringComparison.Ordinal)) throw new InvalidDataException("The cell isn't an amount.");
                var cents = decimal.Parse(Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) * 100;
                return cents == decimal.Truncate(cents) ? (long)cents : throw new InvalidDataException("The amount has parts of a cent.");
            }
        }

        /// <summary>The date, from Excel's day number. Null when the cell is empty.</summary>
        public DateOnly? Day => Text.Length == 0 ? null
            : IsText || !Format.Contains("yyyy", StringComparison.Ordinal) ? throw new InvalidDataException("The cell isn't a date.")
            : DateOnly.FromDateTime(DateTime.FromOADate(int.Parse(Text, CultureInfo.InvariantCulture)));
    }

    [GeneratedRegex("([A-Z]+)([0-9]+)")]
    private static partial Regex Address();
}
