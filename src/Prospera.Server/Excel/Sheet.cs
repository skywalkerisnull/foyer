namespace Prospera.Server.Excel;

/// <summary>A column of a sheet's table.</summary>
/// <param name="Header">Its heading.</param>
/// <param name="Total">Whether <see cref="Sheet.AddTotals"/> adds it up. Only for money and numbers.</param>
internal sealed record Column(string Header, bool Total = false);

/// <summary>
/// One sheet: a title, notes, facts (a name and a value on each line) and one table. Lines go in that order, so an address in
/// the sheet is known as soon as it is written.
/// </summary>
internal sealed class Sheet
{
    /// <summary>What Excel can hold.</summary>
    private const int MostRows = 1_048_576, MostColumns = 16_384;

    private readonly List<(string Label, Cell Value)> facts = [];
    private readonly string[] asked;
    private readonly List<Cell[]> rows = [];
    private bool started;

    internal Sheet(string name, string title, IEnumerable<string> notes, IEnumerable<Column> columns)
    {
        (Name, Title, Notes, Columns) = (name, title, [.. notes], [.. columns]);
        asked = [.. Columns.Select(c => c.Header)];
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Columns =
        [
            .. Columns.Select(c =>
            {
                var free = c.Header;
                for (var number = 2; !taken.Add(free); number++) free = FormattableString.Invariant($"{c.Header} ({number})");
                return c with { Header = free };
            }),
        ];
        if (Columns.Count > MostColumns) throw new ArgumentException("A sheet can't have that many columns.", nameof(columns));
    }

    /// <summary>Its name on the tab, which may differ from the one asked for: see <see cref="Workbook.AddSheet"/>.</summary>
    public string Name { get; }

    /// <summary>How many rows the table has, without its headings and totals.</summary>
    public int RowCount => rows.Count;

    internal string Title { get; }
    internal IReadOnlyList<string> Notes { get; }

    /// <summary>Its columns. A heading that is there already gets a number, as a sheet's name does.</summary>
    internal IReadOnlyList<Column> Columns { get; }
    internal IReadOnlyList<(string Label, Cell Value)> Facts => facts;
    internal IReadOnlyList<Cell[]> Rows => rows;
    internal Cell[]? Totals { get; private set; }

    /// <summary>The row of the table's headings.</summary>
    internal int HeaderRow => 2 + Notes.Count + facts.Count;

    /// <summary>The row the next <see cref="AddRow"/> writes, for a formula that refers to its own row.</summary>
    public int NextRow
    {
        get
        {
            started = true;
            return HeaderRow + 1 + rows.Count;
        }
    }

    /// <summary>Adds a line above the table, such as a rate that the table's formulas use. Only before the first row.</summary>
    /// <returns>The address of its value, <c>$B$4</c>, which stays the same when a formula is copied.</returns>
    public string AddFact(string label, Cell value)
    {
        if (started) throw new InvalidOperationException("Add facts before rows: they move the table down.");
        facts.Add((label, value));
        return $"$B${HeaderRow - 1}";
    }

    /// <summary>Adds a row to the table. Cells left out at the end are empty.</summary>
    /// <returns>Its row number.</returns>
    public int AddRow(params IEnumerable<Cell> cells)
    {
        var row = cells.ToArray();
        if (row.Length > Columns.Count) throw new ArgumentException("The row has more cells than the table has columns.", nameof(cells));
        if (Totals is not null) throw new InvalidOperationException("The totals are already there.");
        var number = NextRow;
        if (number >= MostRows) throw new InvalidOperationException("A sheet can't have that many rows.");
        rows.Add(row);
        return number;
    }

    /// <summary>
    /// Adds a last row, outside the filter, that adds up each column marked <see cref="Column.Total"/>. When the table is filtered
    /// in Excel, it adds up what is shown.
    /// </summary>
    public void AddTotals(string label = "Total")
    {
        if (rows.Count == 0 || Totals is not null) return;
        started = true;
        Totals =
        [
            .. Columns.Select((column, i) =>
            {
                if (!column.Total) return i == 0 ? Cell.Text(label) : Cell.Blank;
                var cells = rows.Where(r => i < r.Length && r[i].Kind != CellKind.Blank).Select(r => r[i]).ToList();
                if (cells.Any(c => c.Kind is not (CellKind.Money or CellKind.Number) || c.Kind != cells[0].Kind)) throw new InvalidOperationException($"The column {column.Header} can't be added up.");
                var sum = cells.Sum(c => c.Value);
                return Cell.Formula($"SUBTOTAL(109,{Range(i)})", cells.Count > 0 && cells[0].Kind == CellKind.Number ? Cell.Number(sum) : Cell.Money(sum));
            }),
        ];
    }

    /// <summary>The address of a table cell, <c>C12</c>, by its column's heading.</summary>
    public string At(string header, int row) => Workbook.Letters(IndexOf(header)) + row.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The addresses of a column's cells in every row so far, <c>C5:C40</c>. There must be a row.</summary>
    /// <param name="header">The column's heading.</param>
    /// <param name="fixedInPlace"><c>$C$5:$C$40</c>, which stays the same when a formula is copied to other rows.</param>
    public string Range(string header, bool fixedInPlace = false)
    {
        if (rows.Count == 0) throw new InvalidOperationException("The table has no rows yet.");
        return Range(IndexOf(header), fixedInPlace);
    }

    private string Range(int column, bool fixedInPlace = false)
    {
        var (letters, dollar) = (Workbook.Letters(column), fixedInPlace ? "$" : "");
        return FormattableString.Invariant($"{dollar}{letters}{dollar}{HeaderRow + 1}:{dollar}{letters}{dollar}{HeaderRow + rows.Count}");
    }

    /// <summary>An address in this sheet as another sheet's formula writes it: <c>'Loan'!$B$4</c>.</summary>
    public string FromElsewhere(string address) => $"{Workbook.Quoted(Name)}!{address}";

    private int IndexOf(string header)
    {
        var at = Array.IndexOf(asked, header);
        if (at < 0) throw new ArgumentException($"No column is called {header}.", nameof(header));
        return Array.LastIndexOf(asked, header) == at ? at : throw new ArgumentException($"More than one column is called {header}.", nameof(header));
    }
}
