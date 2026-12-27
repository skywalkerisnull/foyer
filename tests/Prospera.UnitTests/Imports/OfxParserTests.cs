using System.Security.Cryptography;
using System.Text;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

public class OfxParserTests
{
    private const string Sgml = """
        OFXHEADER:100
        DATA:OFXSGML
        VERSION:102

        <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>AUD
        <BANKACCTFROM><BANKID>062000<ACCTID>12345678<ACCTTYPE>SAVINGS</BANKACCTFROM>
        <BANKTRANLIST><DTSTART>20261201<DTEND>20261225
        <STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20261225120000[10:AEST]<TRNAMT>-4.50<FITID>T-1<NAME>FISH &amp; CHIPS<MEMO>Card 1234 5678 9012 3456
        </STMTTRN>
        <STMTTRN><TRNTYPE>CREDIT<DTPOSTED>20261224<TRNAMT>100.00<FITID>1234567820261224<MEMO>PAY</STMTTRN>
        </BANKTRANLIST>
        <LEDGERBAL><BALAMT>195.50<DTASOF>20261225</LEDGERBAL>
        <AVAILBAL><BALAMT>999.00<DTASOF>20261225</AVAILBAL>
        </STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
        """;

    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?OFX OFXHEADER="200" VERSION="211" SECURITY="NONE" OLDFILEUID="NONE" NEWFILEUID="NONE"?>


        <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>AUD</CURDEF>
        <BANKACCTFROM><BANKID>062000</BANKID><ACCTID>12345678</ACCTID><ACCTTYPE>SAVINGS</ACCTTYPE></BANKACCTFROM>
        <BANKTRANLIST><DTSTART>20261201</DTSTART><DTEND>20261225</DTEND>
        <STMTTRN><TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20261225120000[10:AEST]</DTPOSTED><TRNAMT>-4.50</TRNAMT><FITID>T-1</FITID><NAME>FISH &amp; CHIPS</NAME><MEMO>Card 1234 5678 9012 3456</MEMO>
        </STMTTRN>
        <STMTTRN><TRNTYPE>CREDIT</TRNTYPE><DTPOSTED>20261224</DTPOSTED><TRNAMT>100.00</TRNAMT><FITID>1234567820261224</FITID><MEMO>PAY</MEMO></STMTTRN>
        </BANKTRANLIST>
        <LEDGERBAL><BALAMT>195.50</BALAMT><DTASOF>20261225</DTASOF></LEDGERBAL>
        <AVAILBAL><BALAMT>999.00</BALAMT><DTASOF>20261225</DTASOF></AVAILBAL>
        </STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
        """;

    private static ParsedFile Parse(string text) => OfxParser.Parse(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData(Sgml)]
    [InlineData(Xml)]
    public void Both_forms_give_the_same_rows(string text)
    {
        var file = Parse(text);

        Assert.Equal(
            [
                new ParsedRow(1, new DateOnly(2026, 12, 25), -450, "FISH & CHIPS Card 3456", "T-1"),
                new ParsedRow(2, new DateOnly(2026, 12, 24), 10000, "PAY", Convert.ToHexStringLower(SHA256.HashData("1234567820261224"u8))),
            ],
            file.Rows);
        Assert.Empty(file.Problems);
        Assert.Equal(19550, file.ClosingBalanceCents);
        Assert.Equal(10000, file.ImpliedOpeningCents);
    }

    [Fact]
    public void A_bad_transaction_is_a_problem_and_leaves_no_opening()
    {
        var file = Parse(Sgml.Replace("-4.50", "4.505", StringComparison.Ordinal));

        Assert.Equal(1, Assert.Single(file.Problems).Line);
        Assert.Equal(2, Assert.Single(file.Rows).Line);
        Assert.Equal(19550, file.ClosingBalanceCents);
        Assert.Null(file.ImpliedOpeningCents);
    }

    [Theory]
    [InlineData("20261231", "20261225", true)]
    [InlineData("20261231", "20261228", true)] // nothing happened in between
    [InlineData("20261231", "20261231", true)]
    [InlineData("20261231", "20261224", false)] // before the last transaction
    [InlineData("20261231", "20270601", false)] // today's balance on an older period
    [InlineData("20261231", null, false)]
    [InlineData(null, "20261225", true)]
    [InlineData(null, "20261226", false)]
    public void The_banks_balance_counts_only_when_it_is_for_the_files_period(string? end, string? asOf, bool counts)
    {
        var text = Sgml.Replace("<DTEND>20261225", end is null ? "" : $"<DTEND>{end}", StringComparison.Ordinal)
            .Replace("<BALAMT>195.50<DTASOF>20261225", "<BALAMT>195.50" + (asOf is null ? "" : $"<DTASOF>{asOf}"), StringComparison.Ordinal);

        var file = Parse(text);

        Assert.Equal(counts ? (19550, 10000) : (null, null), (file.ClosingBalanceCents, file.ImpliedOpeningCents));
    }

    [Theory]
    [InlineData(Sgml)]
    [InlineData(Xml)]
    public void Rows_on_one_line_have_numbers_of_their_own(string text)
    {
        var oneLine = text.Replace("100.00", "nonsense", StringComparison.Ordinal).ReplaceLineEndings("");

        var file = Parse(oneLine);

        Assert.Equal((1, 2), (Assert.Single(file.Rows).Line, Assert.Single(file.Problems).Line));
    }

    [Fact]
    public void Document_types_and_entities_are_refused()
    {
        const string Declaration = "<!DOCTYPE OFX [<!ENTITY x SYSTEM \"file:///etc/hostname\">]>\n<OFX>";
        var text = Xml.Replace("<OFX>", Declaration, StringComparison.Ordinal).Replace("PAY", "&x;", StringComparison.Ordinal);

        Assert.Throws<ImportFileException>(() => Parse(text));
        // Without the XML line it is read as SGML, which has no entities to expand.
        Assert.Equal("&x;", Parse(text[text.IndexOf("<!DOCTYPE", StringComparison.Ordinal)..]).Rows[1].Description);
    }

    [Fact]
    public void Two_accounts_in_one_file_are_read_apart()
    {
        var other = Sgml[Sgml.IndexOf("<STMTTRNRS>", StringComparison.Ordinal)..].Replace("12345678", "87654321", StringComparison.Ordinal);

        var files = OfxParser.ParseAll(Encoding.UTF8.GetBytes(Sgml + other));

        Assert.Equal(["5678", "4321"], files.Select(f => f.Account.LastFour));
        // Each has its own two rows and its own balance; a row is numbered by its place in the whole file.
        Assert.Equal([[1, 2], [3, 4]], files.Select(f => f.Rows.Select(r => r.Line).ToArray()));
        Assert.All(files, f => Assert.Equal(19550, f.ClosingBalanceCents));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("<?xml version=\"1.0\"?><OFX><STMTTRN>")]
    [InlineData("<OFX></OFX>")]
    public void What_is_not_a_statement_is_refused(string text) => Assert.Throws<ImportFileException>(() => Parse(text));

    [Fact]
    public void Limits_are_enforced()
    {
        Assert.Throws<ImportFileException>(() => OfxParser.Parse(new byte[5 * 1024 * 1024 + 1]));
        Assert.Throws<ImportFileException>(() => Parse("<OFX>" + string.Concat(Enumerable.Repeat("<STMTTRN>", 20_001))));
        Assert.Throws<ImportFileException>(() => Parse("<?xml version=\"1.0\"?>" + string.Concat(Enumerable.Repeat("<a>", 1_000_000))));
        Assert.Throws<ImportFileException>(() => Parse(new string('<', 5_000_000)));
    }

    [Theory]
    [InlineData("USD", "USD")]
    [InlineData(" nzd ", "NZD")]
    [InlineData("12345678", "a currency other than Australian dollars")]
    public void A_file_in_another_currency_is_refused(string currency, string said)
    {
        foreach (var text in (string[])[Sgml.Replace("<CURDEF>AUD", "<CURDEF>" + currency, StringComparison.Ordinal), Xml.Replace("<CURDEF>AUD", "<CURDEF>" + System.Net.WebUtility.HtmlEncode(currency), StringComparison.Ordinal)])
        {
            var refused = Assert.Throws<ImportFileException>(() => Parse(text));
            Assert.Equal($"This file is in {said}. Prospera only keeps Australian dollars.", refused.Message);
        }
    }

    [Theory]
    [InlineData("<CURDEF>aud")]
    [InlineData("<CURDEF>")]
    [InlineData("")]
    public void One_in_Australian_dollars_or_that_does_not_say_is_read(string currency) =>
        Assert.Equal(2, Parse(Sgml.Replace("<CURDEF>AUD", currency, StringComparison.Ordinal)).Rows.Count);

    /// <summary>Each account of a file says its own.</summary>
    [Fact]
    public void One_account_in_another_currency_refuses_the_file_when_it_has_rows()
    {
        static string Account(string number, string currency, string rows) =>
            $"<STMTTRNRS><STMTRS>{currency}<BANKACCTFROM><BANKID>062000<ACCTID>{number}</BANKACCTFROM><BANKTRANLIST>{rows}</BANKTRANLIST></STMTRS></STMTTRNRS>";
        const string Row = "<STMTTRN><DTPOSTED>20261224<TRNAMT>1.00<NAME>PAY</STMTTRN>";
        static string File(params string[] accounts) => $"<OFX><BANKMSGSRSV1>{string.Concat(accounts)}</BANKMSGSRSV1></OFX>";

        Assert.Throws<ImportFileException>(() => OfxParser.ParseAll(Encoding.UTF8.GetBytes(File(Account("11112222", "<CURDEF>AUD", Row), Account("33334444", "<CURDEF>USD", Row)))));
        Assert.Single(OfxParser.ParseAll(Encoding.UTF8.GetBytes(File(Account("33334444", "<CURDEF>USD", ""), Account("11112222", "", Row)))));
    }

    /// <summary>CURRENCY says what the amount is in. ORIGCURRENCY says what it was before the bank made it dollars.</summary>
    [Fact]
    public void A_transaction_in_another_currency_is_a_problem_and_one_already_converted_is_not()
    {
        const string From = "<TRNAMT>-4.50";
        var file = Parse(Sgml.Replace(From, From + "<CURRENCY><CURRATE>1.5<CURSYM>USD</CURRENCY>", StringComparison.Ordinal));
        Assert.Equal("The amount is in USD, not Australian dollars.", Assert.Single(file.Problems).Reason);
        Assert.Equal(2, Parse(Sgml.Replace(From, From + "<ORIGCURRENCY><CURRATE>1.5<CURSYM>USD</ORIGCURRENCY>", StringComparison.Ordinal)).Rows.Count);
        Assert.Equal(2, Parse(Sgml.Replace(From, From + "<CURRENCY><CURRATE>1<CURSYM>AUD</CURRENCY>", StringComparison.Ordinal)).Rows.Count);
    }
}
