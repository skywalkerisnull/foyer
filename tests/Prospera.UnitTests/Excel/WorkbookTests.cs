using System.Xml.Linq;
using Prospera.Server.Excel;
using Prospera.Tests.Excel;

namespace Prospera.UnitTests.Excel;

/// <summary>What the Excel files hold, read back from the file.</summary>
public class WorkbookTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static ExcelFile Read(Workbook book) => new(book.ToStream().ToArray());

    private static ExcelFile.ExcelCell Written(Cell cell)
    {
        var book = new Workbook();
        book.AddSheet("One", "One", [], new Column("A")).AddRow(cell);
        return Read(book)["One"].Rows[0]["A"];
    }

    [Theory]
    [InlineData(0, "0.00")]
    [InlineData(5, "0.05")]
    [InlineData(-5, "-0.05")]
    [InlineData(-123456, "-1234.56")]
    [InlineData(110, "1.10")]
    [InlineData(9_007_199_254_740_993, "90071992547409.93")]
    [InlineData(long.MinValue, "-92233720368547758.08")]
    public void Cents_become_dollars_digit_by_digit(long cents, string dollars)
    {
        var cell = Written(Cell.Money(cents));

        Assert.Equal((dollars, false, "\"$\"#,##0.00;-\"$\"#,##0.00"), (cell.Text, cell.IsText, cell.Format));
    }

    // The numbers Excel gives these days.
    [Theory]
    [InlineData(1900, 3, 1, "61")]
    [InlineData(2000, 1, 1, "36526")]
    [InlineData(2026, 12, 26, "46382")]
    public void Dates_are_real_dates(int year, int month, int day, string number)
    {
        var cell = Written(Cell.Date(new(year, month, day)));

        Assert.Equal((number, false, "d mmm yyyy"), (cell.Text, cell.IsText, cell.Format));
        Assert.Equal(new DateOnly(year, month, day), cell.Day);
    }

    [Fact]
    public void A_day_before_Excels_calendar_is_written_out() => Assert.Equal(("1899-12-31", true), (Written(Cell.Date(new(1899, 12, 31))).Text, Written(Cell.Date(new(1899, 12, 31))).IsText));

    [Theory]
    [InlineData("=1+1")]
    [InlineData("=HYPERLINK(\"https://example.com\",\"Refund\")")]
    [InlineData("+61 400 000 000")]
    [InlineData("-5")]
    [InlineData("@SUM(A1)")]
    [InlineData("\t=1+1")]
    [InlineData("007")]
    [InlineData("  two  spaces ")]
    [InlineData("<b>&amp; \"Ünï\" 🏖")]
    public void Text_stays_text(string text)
    {
        var cell = Written(Cell.Text(text));

        // 49 is Excel's text format: editing the cell doesn't make a formula of it either.
        Assert.Equal((text, true, null, "49"), (cell.Text, cell.IsText, cell.Formula, cell.Format));
    }

    [Fact]
    public void What_XML_or_Excel_cannot_hold_is_left_out()
    {
        Assert.Equal("abc", Written(Cell.Text("a\0b\u0001\uFFFF\uD83Cc\uDFD6")).Text);
        Assert.Equal("one\ntwo\nthree", Written(Cell.Text("one\r\ntwo\rthree")).Text);
        Assert.Equal(32_767, Written(Cell.Text(new string('x', 40_000))).Text.Length);
        // Excel reads _x0041_ as A unless its underscore is escaped.
        Assert.Equal("_x005F_x0041_ and _x1", Written(Cell.Text("_x0041_ and _x1")).Text);
    }

    [Fact]
    public void Rates_and_numbers()
    {
        Assert.Equal(("0.0584", "10"), (Written(Cell.Rate(584)).Text, Written(Cell.Rate(584)).Format));
        Assert.Equal(("-0.1500", false), (Written(Cell.Rate(-1500)).Text, Written(Cell.Rate(-1500)).IsText));
        Assert.Equal(("1234", "3"), (Written(Cell.Number(1234)).Text, Written(Cell.Number(1234)).Format));
    }

    /// <summary>The example in the design: $1,000 at 6% a year is $5 a month, then $4.52 on the $904.00 left after paying $101.</summary>
    [Fact]
    public void Formulas_have_a_value_and_reach_facts_rows_and_other_sheets()
    {
        var book = new Workbook();
        var loan = book.AddSheet("Sam's loan", "Loan interest", ["An estimate."], new("Month"), new("Owed"), new("Interest", Total: true));
        var rate = loan.AddFact("Rate a year", Cell.Rate(600));
        foreach (var (month, owed, interest) in new[] { (new DateOnly(2027, 1, 31), 100_000L, 500L), (new(2027, 2, 28), 90_400, 452) })
        {
            var row = loan.NextRow;
            loan.AddRow(Cell.Date(month), Cell.Money(owed), Cell.Formula($"ROUND({loan.At("Owed", row)}*{rate}/12,2)", Cell.Money(interest)));
        }

        var sum = loan.Range("Interest");
        loan.AddTotals();
        var summary = book.AddSheet("Summary", "Summary", []);
        summary.AddFact("Interest", Cell.Formula($"SUM({loan.FromElsewhere(sum)})", Cell.Money(952)));
        summary.AddFact("Last month", Cell.Formula($"TEXT({loan.FromElsewhere("A6")},\"mmmm\")", Cell.Text("February")));

        var file = Read(book);
        var sheet = file["Sam's loan"];
        Assert.Equal("Loan interest\nAn estimate.\nRate a year", sheet.Notes);
        Assert.Equal(("$B$3", "0.0600"), (rate, sheet["B3"].Text));
        Assert.Equal(("ROUND(B5*$B$3/12,2)", 500), (sheet["C5"].Formula, sheet["C5"].Cents));
        Assert.Equal(("ROUND(B6*$B$3/12,2)", 452), (sheet["C6"].Formula, sheet["C6"].Cents));
        Assert.Equal(("SUBTOTAL(109,C5:C6)", 952, true), (sheet.Totals["Interest"].Formula, sheet.Totals["Interest"].Cents, sheet.Totals["Interest"].Bold));
        Assert.Equal("Total", sheet.Totals["Month"].Text);
        Assert.Equal("", sheet.Totals["Owed"].Text);
        Assert.Equal(("SUM('Sam''s loan'!C5:C6)", 952), (file["Summary"]["B2"].Formula, file["Summary"]["B2"].Cents));
        Assert.Equal(("TEXT('Sam''s loan'!A6,\"mmmm\")", "February", true), (file["Summary"]["B3"].Formula, file["Summary"]["B3"].Text, file["Summary"]["B3"].IsText));
        Assert.Equal("1", file.Workbook.Element(Main + "calcPr")!.Attribute("fullCalcOnLoad")!.Value);
    }

    [Fact]
    public void Mistakes_in_a_formula_or_a_table_are_refused()
    {
        var sheet = new Workbook().AddSheet("One", "One", [], new Column("A"), new Column("B", Total: true));
        Assert.Throws<ArgumentException>(() => Cell.Formula("=1+1", Cell.Number(2)));
        Assert.Throws<ArgumentException>(() => Cell.Formula("1+1", Cell.Blank));
        Assert.Throws<InvalidOperationException>(() => sheet.Range("A"));
        Assert.Throws<ArgumentException>(() => sheet.At("C", 1));
        Assert.Throws<ArgumentException>(() => sheet.AddRow(Cell.Blank, Cell.Blank, Cell.Blank));
        sheet.AddRow(Cell.Blank, Cell.Text("words"));
        Assert.Throws<InvalidOperationException>(() => sheet.AddFact("Late", Cell.Number(1)));
        Assert.Throws<InvalidOperationException>(() => sheet.AddTotals());
        Assert.Throws<InvalidOperationException>(() => new Workbook().ToStream());
    }

    [Fact]
    public void Columns_with_one_heading_keep_their_own_totals()
    {
        var book = new Workbook();
        var sheet = book.AddSheet("One", "One", [], new Column("Date"), new Column("Alex's part", Total: true), new Column("Alex's part", Total: true), new Column("DATE"));
        sheet.AddRow(Cell.Blank, Cell.Money(100), Cell.Money(7));
        sheet.AddRow(Cell.Blank, Cell.Money(20), Cell.Money(5));
        sheet.AddTotals();

        var one = Read(book)["One"];
        Assert.Equal(("SUBTOTAL(109,B3:B4)", 120), (one["B5"].Formula, one["B5"].Cents));
        Assert.Equal(("SUBTOTAL(109,C3:C4)", 12), (one["C5"].Formula, one["C5"].Cents));
        Assert.Equal(["Date", "Alex's part", "Alex's part (2)", "DATE (2)"], one.Headings);
        // Asked for by that heading, it could be either.
        Assert.Throws<ArgumentException>(() => sheet.At("Alex's part", 3));
        Assert.Throws<ArgumentException>(() => sheet.Range("Alex's part"));
    }

    [Fact]
    public void Headings_are_bold_stay_in_view_and_filter_the_table()
    {
        var book = new Workbook();
        var sheet = book.AddSheet("One", "Title", ["Note"], new Column("Name"), new Column("Amount", Total: true));
        sheet.AddRow(Cell.Text("A rather long name, for the width"), Cell.Money(100));
        sheet.AddRow(Cell.Text("B"));
        sheet.AddTotals();
        var empty = book.AddSheet("Empty", "Nothing", [], new Column("Name"));
        empty.AddTotals();
        var many = book.AddSheet("Many", "Many facts", [], new Column("Name"));
        for (var i = 0; i < 12; i++) many.AddFact($"Fact {i}", Cell.Number(i));

        var file = Read(book);
        var one = file["One"];
        Assert.Equal(("A3:B5", 3), (one.Filter, one.HeaderRow));
        Assert.True(one["A3"].Bold && one["B3"].Bold && !one["A4"].Bold);
        var pane = one.Xml.Descendants(Main + "pane").Single();
        Assert.Equal(("3", "A4", "frozen"), (pane.Attribute("ySplit")!.Value, pane.Attribute("topLeftCell")!.Value, pane.Attribute("state")!.Value));
        var widths = one.Xml.Descendants(Main + "col").Select(c => (int)c.Attribute("width")!).ToList();
        Assert.Equal((35, 10), (widths[0], widths[1]));
        Assert.Equal(100, one.Totals["Amount"].Cents);
        Assert.Equal(("A2:A2", 0), (file["Empty"].Filter, file["Empty"].Rows.Count));
        // So many lines kept in view would leave no room for the rows on a phone.
        Assert.Empty(file["Many"].Xml.Descendants(Main + "pane"));
    }

    [Fact]
    public void Sheet_names_are_ones_Excel_takes()
    {
        var book = new Workbook();
        string Named(string name) => book.AddSheet(name, "Title", []).Name;

        Assert.Equal("Bills income", Named("Bills/income"));
        Assert.Equal("bills income (2)", Named("bills:income"));
        Assert.Equal("Sheet", Named("''"));
        Assert.Equal("Sheet History", Named("History"));
        Assert.Equal(new string('x', 31), Named(new string('x', 40)));
        Assert.Equal(new string('x', 27) + " (2)", Named(new string('X', 40).ToLowerInvariant()));
        Assert.Equal(6, Read(book).Names.Count);
    }

    [Fact]
    public void Fractions_keep_the_digits_a_spreadsheet_does()
    {
        var third = Written(Cell.Exact(-1, 3));
        Assert.Equal(("-0.333333333333333", "\"$\"#,##0.0000;-\"$\"#,##0.0000"), (third.Text, third.Format));
        // January's first 21 nights in LoanInterestTests.
        Assert.Equal("1611.764383561643836", Written(Cell.Exact(46_000_000L * 609 * 21, 365_000_000)).Text);
        Assert.Equal(("0.0584", "0.125", "0.0000"), (Written(Cell.Rate(584)).Text, Written(Cell.Rate(1, 8)).Text.TrimEnd('0'), Written(Cell.Exact(0, 7)).Text));
        Assert.Throws<ArgumentOutOfRangeException>(() => Cell.Exact(1, 0));
    }

    [Fact]
    public void Columns_after_Z()
    {
        Assert.Equal(["A", "Z", "AA", "AZ", "BA", "ZZ", "AAA", "XFD"], new[] { 0, 25, 26, 51, 52, 701, 702, 16_383 }.Select(Workbook.Letters));
    }
}
