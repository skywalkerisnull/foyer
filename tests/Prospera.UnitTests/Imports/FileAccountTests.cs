using Prospera.Contracts.V1;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

/// <summary>What files say about their accounts. Every number is invented.</summary>
public class FileAccountTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    private static ParsedFile Sample(string name)
    {
        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Imports", "Samples", name));
        var format = FileKind.Detect(name, content)!.Value;
        return ImportReader.Read(format, content, format == ImportFormat.Csv ? ImportReader.ChooseMapping(content, null, Today) : null, Today);
    }

    [Theory]
    [InlineData("leading-zeros.ofx", "00123456", "062000", "3456", AccountKind.Transaction, "Wattle Mutual", null)]
    [InlineData("masked-card.ofx", null, null, "9002", AccountKind.CreditCard, null, null)]
    [InlineData("number-column.csv", "00123456", "062000", "3456", null, null, null)]
    [InlineData("bsb-and-name.csv", "000123456", "032000", "3456", AccountKind.Savings, null, "Rainy day saver")]
    [InlineData("above-the-header.csv", "99887766", "062000", "7766", null, null, "Home expenses")]
    [InlineData("quicken.qif", null, null, "4821", null, null, "Everyday 4821")]
    public void A_file_says_what_it_can_about_its_account(string file, string? number, string? bsb, string? lastFour, AccountKind? kind, string? bank, string? name)
    {
        var account = Sample(file).Account;

        Assert.Equal((number, bsb, lastFour, kind, bank, name), (account.Number, account.Bsb, account.LastFour, account.Kind, account.Bank, account.Name));
    }

    [Fact]
    public void A_column_with_two_numbers_is_two_accounts()
    {
        var parts = CsvAccount.ReadAll(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Imports", "Samples", "two-numbers.csv")));

        Assert.Equal(["11112222", "33334444"], parts.Select(p => p.Account.Number));
    }

    [Theory]
    [InlineData("number-column.csv", 2)]
    [InlineData("bsb-and-name.csv", 2)]
    [InlineData("above-the-header.csv", 2)]
    public void Lines_about_the_account_are_not_rows_or_problems(string file, int rows)
    {
        var parsed = Sample(file);

        Assert.Equal((rows, 0), (parsed.Rows.Count, parsed.Problems.Count));
    }

    [Theory]
    [InlineData("12345678", "12345678", null, "5678")]
    [InlineData(" 0000 1234 ", "00001234", null, "1234")]
    [InlineData("=\"0012345678\"", "0012345678", null, "5678")]
    [InlineData("032-000123456", "123456", "032000", "3456")]
    [InlineData("4564 1111 2222 3333", "4564111122223333", null, "3333")]
    [InlineData("4564 xxxx xxxx 3333", null, null, "3333")]
    [InlineData("****3333", null, null, "3333")]
    [InlineData("456412XXXXXX", null, null, null)]
    [InlineData("4821", null, null, "4821")]
    [InlineData("12", null, null, null)]
    [InlineData("Everyday", null, null, null)]
    public void Numbers_are_read_however_they_are_written(string text, string? number, string? bsb, string? lastFour) =>
        Assert.Equal((number, bsb, lastFour), FileAccount.ReadNumber(text));

    [Theory]
    [InlineData("Transactions_4821.csv", "4821")]
    [InlineData("062-000 12345678 2026-12-01 to 2026-12-25.csv", "5678")]
    [InlineData("export 123456784821 25-12-2026.csv", "4821")]
    [InlineData("statement-20261225.csv", null)]
    [InlineData("statement Dec 2026.ofx", null)]
    [InlineData("bank.csv", null)]
    public void A_files_name_is_a_last_hint(string name, string? ending) => Assert.Equal(ending, FileAccount.EndingInFileName(name));
}
