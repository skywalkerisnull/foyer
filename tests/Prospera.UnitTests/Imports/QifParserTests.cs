using System.Text;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

public class QifParserTests
{
    private static ParsedFile Parse(string text) => QifParser.Parse(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("Bank")]
    [InlineData("CCard")]
    public void Reads_bank_and_card_sections(string type)
    {
        var file = Parse($"!Type:{type}\r\nD03/04/2026\r\nT-1,234.50\r\nPSHOP\r\nMCard 1234567890\r\n^\r\nD25/12'26\r\nU5.00\r\nPPAY\r\n");

        Assert.Equal(
            [new ParsedRow(2, new DateOnly(2026, 4, 3), -123450, "SHOP Card 7890", null), new ParsedRow(7, new DateOnly(2026, 12, 25), 500, "PAY", null)],
            file.Rows);
        Assert.Null(file.ClosingBalanceCents);
        Assert.Null(file.ImpliedOpeningCents);
    }

    [Fact]
    public void Dates_are_day_first_so_month_first_is_a_problem()
    {
        var file = Parse("!Type:Bank\nD12/25/2026\nT1.00\n^\nD25/12/26\nT1.00\n^\n^\n");

        Assert.Equal(2, Assert.Single(file.Problems).Line);
        Assert.Single(file.Rows);
    }

    [Fact]
    public void Other_sections_and_splits_are_passed_over()
    {
        var file = Parse("!Type:Cat\nNFood\n^\n!Account\nNEveryday\nTBank\n^\n!Type:Bank\nD25/12/2026\nT-3.00\nPSHOP\nSFood\n$-1.00\nSHome\n$-2.00\n^\n");

        Assert.Equal(new ParsedRow(9, new DateOnly(2026, 12, 25), -300, "SHOP", null), Assert.Single(file.Rows));
        Assert.Empty(file.Problems);
    }

    [Theory]
    [InlineData("hello\n")]
    [InlineData("!Type:Bank\n")]
    [InlineData("!Type:Invst\nD25/12/2026\nT1.00\n^\n")]
    public void What_is_not_one_accounts_statement_is_refused(string text) => Assert.Throws<ImportFileException>(() => Parse(text));

    [Fact]
    public void Two_accounts_in_one_file_are_read_apart()
    {
        var files = QifParser.ParseAll("!Account\nNA\n^\n!Type:Bank\nD25/12/2026\nT1.00\n^\n!Account\nNB\n^\n!Type:CCard\nD25/12/2026\nT2.00\n^\n"u8.ToArray());

        Assert.Equal(["A", "B"], files.Select(f => f.Account.Name));
        Assert.Equal([100, 200], files.Select(f => Assert.Single(f.Rows).AmountCents));
        Assert.Equal(Prospera.Contracts.V1.AccountKind.CreditCard, files[1].Account.Kind);
    }

    [Fact]
    public void Limits_are_enforced()
    {
        Assert.Throws<ImportFileException>(() => QifParser.Parse(new byte[5 * 1024 * 1024 + 1]));
        Assert.Throws<ImportFileException>(() => Parse("!Type:Bank\n" + string.Concat(Enumerable.Repeat("D25/12/2026\nT1\n^\n", 20_001))));
    }

    [Fact]
    public void Every_row_has_a_number_of_its_own_problems_included()
    {
        var file = QifParser.Parse("!Type:Bank\nD03/02/2026\nT-1.00\nPOne\n^\nDnonsense\nT-2.00\nPTwo\n^\nD05/02/2026\nT-3.00\nPThree\n^\n"u8.ToArray());

        Assert.Equal([2, 10], file.Rows.Select(r => r.Line));
        Assert.Equal(6, Assert.Single(file.Problems).Line);
    }

    /// <summary>QIF has nowhere to say a currency but in the amounts.</summary>
    [Theory]
    [InlineData("US$12.00")]
    [InlineData("USD 12.00")]
    [InlineData("12.00 USD")]
    public void An_amount_in_another_currency_is_a_problem(string amount) =>
        Assert.Single(QifParser.Parse(Encoding.UTF8.GetBytes($"!Type:Bank\nD01/12/2026\nT{amount}\nPInvented Grocer\n^\n")).Problems);
}
