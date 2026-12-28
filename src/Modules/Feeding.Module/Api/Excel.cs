using OfficeOpenXml;

namespace Feeding.Module.Api;

/// <summary>Excel workbooks, through EPPlus as in the application before this. Its licence is free for a family's own use, and only for that.</summary>
internal static partial class Excel
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string About = "About";
    private const string ZoneSaid = "Time zone";

    static Excel() => ExcelPackage.License.SetNonCommercialPersonal("Foyer");

    /// <summary>A sheet for each, and one that says what they are. Its time zone is read when the file is brought in again.</summary>
    public static byte[] Write(IEnumerable<Table> tables, Span days, TimeZoneInfo zone, DateTime now)
    {
        using var book = new ExcelPackage();
        foreach (var table in tables)
        {
            var sheet = book.Workbook.Worksheets.Add(table.Name);
            for (var c = 0; c < table.Columns.Count; c++)
            {
                Put(sheet.Cells[1, c + 1], table.Columns[c]);
                var cells = table.Rows.Select(r => r[c]).ToList();
                if (cells.Find(v => v is DateTime or DateOnly) is { } time) sheet.Cells[2, c + 1, table.Rows.Count + 1, c + 1].Style.Numberformat.Format = time is DateTime ? "dd/mm/yyyy hh:mm" : "dd/mm/yyyy";
                for (var r = 0; r < cells.Count; r++) Put(sheet.Cells[r + 2, c + 1], cells[r]);
                sheet.Column(c + 1).Width = cells.Exists(v => v is DateTime) ? 18 : Math.Clamp(cells.OfType<string>().Append(table.Columns[c]).Max(w => w.Length) + 3, 12, 60);
            }

            sheet.Row(1).Style.Font.Bold = true;
            sheet.View.FreezePanes(2, 1);
        }

        var about = book.Workbook.Worksheets.Add(About);
        var said = new (string, object?)[]
        {
            ("Taken out", LocalTimes.ToLocal(now, zone)), (ZoneSaid, zone.Id), ("First day", days == Span.All || days.First == Span.All.First ? "All" : days.First), ("Last day", days.Last == Span.All.Last ? "All" : days.Last),
            ("Units", "mL, kg, cm and °C"), ("Deleted records", "Not in this file"),
        };
        for (var r = 0; r < said.Length; r++)
        {
            Put(about.Cells[r + 1, 1], said[r].Item1);
            Put(about.Cells[r + 1, 2], said[r].Item2);
            if (said[r].Item2 is DateTime or DateOnly) about.Cells[r + 1, 2].Style.Numberformat.Format = said[r].Item2 is DateTime ? "dd/mm/yyyy hh:mm" : "dd/mm/yyyy";
            about.Cells[r + 1, 2].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Left;
        }

        about.Column(1).Style.Font.Bold = true;
        (about.Column(1).Width, about.Column(2).Width) = (20, 30);
        return book.GetAsByteArray();
    }

    private static void Put(ExcelRange cell, object? value)
    {
        cell.Value = value switch { "" => null, DateOnly day => day.ToDateTime(TimeOnly.MinValue), string { Length: > 32_767 } long_ => long_[..32_767], _ => value };
        // Kept as words, as Excel itself marks what's typed after an apostrophe: otherwise it's worked out as a sum once somebody edits the cell.
        if (value is string { Length: > 0 } words && words[0] is '=' or '+' or '-' or '@' or '\t' or '\r') cell.Style.QuotePrefix = true;
    }
}
