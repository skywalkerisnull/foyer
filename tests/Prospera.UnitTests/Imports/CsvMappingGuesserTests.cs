using System.Text;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

public class CsvMappingGuesserTests
{
    private static CsvMapping? Guess(string text) => CsvMappingGuesser.Guess(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void CommBank_without_a_header() => Assert.Equal(
        new CsvMapping(false, 0, 2, 1, null, null, 3, "dd/MM/yyyy", false),
        Guess("25/12/2026,\"-4.50\",\"COFFEE SYDNEY\",\"+95.50\"\n24/12/2026,\"+100.00\",\"PAY\",\"+100.00\"\n"));

    [Fact]
    public void ANZ_without_a_header() => Assert.Equal(
        new CsvMapping(false, 0, 2, 1, null, null, null, "dd/MM/yyyy", false),
        Guess("25/12/2026,-4.50,COFFEE SYDNEY\n03/04/2026,100.00,PAY\n"));

    [Fact]
    public void NAB_with_a_header() => Assert.Equal(
        new CsvMapping(true, 0, 5, 1, null, null, 6, "dd MMM yy", false),
        Guess("Date,Amount,Account Number,,Transaction Type,Transaction Details,Balance,Category,Merchant Name\n25 Dec 26,-4.50,123456789,,DEBIT CARD,COFFEE,95.50,Food,Cafe\n"));

    /// <summary>As NAB's file was in December 2026, with a second date at the end.</summary>
    [Theory]
    [InlineData("25 Dec 26", "123456789", "dd MMM yy")]
    [InlineData("25-Dec-26", "1.23E+08", "dd-MMM-yy")] // opened in Excel and saved again
    public void NAB_with_the_date_it_was_processed(string date, string account, string format)
    {
        var file = "Date,Amount,Account Number,,Transaction Type,Transaction Details,Balance,Category,Merchant Name,Processed On\n"
            + $"{date},41.15,{account},,TRANSFER CREDIT,ONLINE Invented one,207.40,Internal transfers,,{date}\n{date},41.15,{account},,TRANSFER CREDIT,ONLINE Invented two,166.25,Internal transfers,,{date}\n";
        Assert.Equal(new CsvMapping(true, 0, 5, 1, null, null, 6, format, false), Guess(file));
        var said = CsvAccount.Read(Encoding.UTF8.GetBytes(file));
        Assert.Equal((account.Contains('E') ? null : "6789", null), (said.LastFour, said.Name)); // a number Excel has shortened says nothing
    }

    /// <summary>Australian English shortens the months to "June", "July" and "Sept"; the rest have three letters.</summary>
    [Theory]
    [InlineData("29 Sept 26", 9)]
    [InlineData("29 Sep 26", 9)]
    [InlineData("29 September 26", 9)]
    [InlineData("29 SEPT 2026", 9)]
    [InlineData("29-Sept-26", 9)]
    [InlineData("29 June 26", 6)]
    [InlineData("29 July 2026", 7)]
    [InlineData("29 Dec. 26", 12)]
    public void A_month_is_read_however_it_is_shortened(string date, int month)
    {
        // Most of the file has another month, so the layout is chosen by that.
        var other = date.Replace(date.Split(' ', '-')[1], "Oct", StringComparison.Ordinal);
        var file = Encoding.UTF8.GetBytes($"Date,Amount,Transaction Details,Balance\n{other},1.00,A,4.00\n{other},1.00,B,3.00\n{date},1.00,C,2.00\n");
        var read = CsvParser.Parse(file, CsvMappingGuesser.Guess(file)!);
        Assert.Empty(read.Problems);
        Assert.Equal(new DateOnly(2026, month, 29), read.Rows[2].Date);
    }

    [Fact]
    public void Westpac_with_a_header() => Assert.Equal(
        new CsvMapping(true, 1, 2, null, 3, 4, 5, "dd/MM/yyyy", false),
        Guess("Bank Account,Date,Narrative,Debit Amount,Credit Amount,Balance,Categories,Serial\n032000123456,25/12/2026,COFFEE,4.50,,95.50,PAYMENT,\n"));

    [Fact]
    public void ING_with_credit_before_debit() => Assert.Equal(
        new CsvMapping(true, 0, 1, null, 3, 2, 4, "dd/MM/yyyy", false),
        Guess("Date,Description,Credit,Debit,Balance\n25/12/2026,COFFEE,,-4.50,95.50\n"));

    [Fact]
    public void Macquarie_with_a_header() => Assert.Equal(
        new CsvMapping(true, 0, 1, null, 3, 4, 5, "dd MMM yyyy", false),
        Guess("Transaction Date,Details,Account,Debit,Credit,Balance,Original Description\n25 Dec 2026,Coffee,Everyday,4.50,,95.50,COFFEE SYDNEY\n"));

    [Fact]
    public void Debit_and_credit_without_a_header() => Assert.Equal(
        new CsvMapping(false, 0, 1, null, 2, 3, 4, "dd/MM/yyyy", false),
        Guess("25/12/2026,COFFEE,4.50,,95.50\n24/12/2026,PAY,,100.00,100.00\n"));

    [Fact]
    public void Dates_are_day_first_unless_that_cannot_be()
    {
        Assert.Equal("dd/MM/yyyy", Guess("03/04/2026,1.00,A\n05/06/2026,1.00,B\n")?.DateFormat);
        Assert.Equal("MM/dd/yyyy", Guess("03/04/2026,1.00,A\n12/25/2026,1.00,B\n")?.DateFormat);
        Assert.Equal("yyyy-MM-dd", Guess("2026-12-25,1.00,A\n")?.DateFormat);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("Date,Amount,Description\n")]
    [InlineData("25/12/2026,COFFEE,SHOP\n")]
    public void No_guess_without_dates_and_amounts(string text) => Assert.Null(Guess(text));
}
