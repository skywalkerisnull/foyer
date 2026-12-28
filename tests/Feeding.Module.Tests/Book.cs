using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;

namespace Feeding.Module.Tests;

/// <summary>A workbook as Excel would find it, read apart from the module's own reader.</summary>
internal sealed class Book : IDisposable
{
    private readonly SpreadsheetDocument file;

    public Book(byte[] bytes)
    {
        file = SpreadsheetDocument.Open(new MemoryStream(bytes), false);
        // Excel offers to repair what isn't as the format says.
        Assert.Equal([], new OpenXmlValidator(FileFormatVersions.Office2019).Validate(file, TestContext.Current.CancellationToken).Select(e => $"{e.Path?.XPath}: {e.Description}"));
    }

    public IEnumerable<string> Names => file.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().Select(s => s.Name!.Value!);
    public int Rows(string sheet) => Of(sheet).Descendants<Row>().Count();
    public IEnumerable<string> Words(string sheet) => Of(sheet).Descendants<Cell>().Select(c => c.InnerText);
    public IEnumerable<string> Headings(string sheet) => Of(sheet).Descendants<Row>().First().Elements<Cell>().Select(c => c.InnerText);
    public bool HasSums => Names.Any(n => Of(n).Descendants<CellFormula>().Any());
    public string Text(string sheet, string at) => Cell(sheet, at) is { DataType.Value: var type } cell && type == CellValues.InlineString ? cell.InnerText : throw new Xunit.Sdk.XunitException($"{sheet} {at} isn't words.");
    public double Figure(string sheet, string at) => Cell(sheet, at) is { DataType: null } cell ? double.Parse(cell.InnerText, CultureInfo.InvariantCulture) : throw new Xunit.Sdk.XunitException($"{sheet} {at} isn't a figure.");
    public bool IsMarkedAsWords(string sheet, string at) => Style(Cell(sheet, at)).QuotePrefix?.Value == true;

    /// <summary>How its figure is shown: "dd/mm/yyyy".</summary>
    public string Shown(string sheet, string at) =>
        file.WorkbookPart!.WorkbookStylesPart!.Stylesheet!.NumberingFormats!.Elements<NumberingFormat>().Single(n => n.NumberFormatId!.Value == Style(Cell(sheet, at)).NumberFormatId!.Value).FormatCode!.Value!;

    private Worksheet Of(string sheet) => ((WorksheetPart)file.WorkbookPart!.GetPartById(file.WorkbookPart.Workbook!.Sheets!.Elements<Sheet>().Single(s => s.Name == sheet).Id!.Value!)).Worksheet!;
    private Cell Cell(string sheet, string at) => Of(sheet).Descendants<Cell>().Single(c => c.CellReference == at);
    private CellFormat Style(Cell cell) => file.WorkbookPart!.WorkbookStylesPart!.Stylesheet!.CellFormats!.Elements<CellFormat>().ElementAt((int)(cell.StyleIndex?.Value ?? 0));
    public void Dispose() => file.Dispose();

    /// <summary>One made here: words, figures and nothing. A <see cref="Cell"/> goes in as it is.</summary>
    public static byte[] Make(Stylesheet? styles, params (string Name, object?[][] Rows)[] sheets)
    {
        using var to = new MemoryStream();
        using (var file = SpreadsheetDocument.Create(to, SpreadsheetDocumentType.Workbook))
        {
            var book = file.AddWorkbookPart();
            book.Workbook = new Workbook(new BookViews(new WorkbookView()), new Sheets());
            if (styles is not null) book.AddNewPart<WorkbookStylesPart>().Stylesheet = styles;
            var shared = book.AddNewPart<SharedStringTablePart>();
            shared.SharedStringTable = new();
            foreach (var (name, rows) in sheets)
            {
                var part = book.AddNewPart<WorksheetPart>();
                part.Worksheet = new Worksheet(new SheetData(rows.Select(r => new Row(r.Select(To)))));
                book.Workbook.Sheets!.AppendChild(new Sheet { Name = name, SheetId = (uint)book.Workbook.Sheets.ChildElements.Count + 1, Id = book.GetIdOfPart(part) });
            }

            Cell To(object? value)
            {
                if (value is Cell made) return made;
                if (value is null) return new();
                if (value is not string words) return new() { CellValue = new(Convert.ToString(value, CultureInfo.InvariantCulture)!) };
                shared.SharedStringTable!.AppendChild(new SharedStringItem(new Text(words)));
                return new() { DataType = CellValues.SharedString, CellValue = new((shared.SharedStringTable.ChildElements.Count - 1).ToString(CultureInfo.InvariantCulture)) };
            }
        }

        return to.ToArray();
    }
}
