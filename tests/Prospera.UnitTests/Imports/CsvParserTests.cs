using System.Text;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

public class CsvParserTests
{
    private static readonly CsvMapping Plain = new(false, 0, 2, 1, null, null, 3, "dd/MM/yyyy", false);
    private static readonly CsvMapping DebitCredit = new(true, 0, 1, null, 2, 3, 4, "dd/MM/yyyy", false);

    private static ParsedFile Parse(string text, CsvMapping? mapping = null) => CsvParser.Parse(Encoding.UTF8.GetBytes(text), mapping ?? Plain);

    [Fact]
    public void Reads_a_file_without_a_header()
    {
        var file = Parse("25/12/2026,-4.50,COFFEE,95.50\n24/12/2026,100.00,PAY,100.00\n");

        Assert.Equal(
            [new ParsedRow(1, new DateOnly(2026, 12, 25), -450, "COFFEE", null), new ParsedRow(2, new DateOnly(2026, 12, 24), 10000, "PAY", null)],
            file.Rows);
        Assert.Empty(file.Problems);
        Assert.Equal(9550, file.ClosingBalanceCents);
        Assert.Equal(0, file.ImpliedOpeningCents);
    }

    [Fact]
    public void The_banks_balance_is_kept_with_its_last_rows_day_when_every_row_could_be_read()
    {
        Assert.Equal((95_50, new DateOnly(2026, 12, 25)), Parse("25/12/2026,-4.50,COFFEE,95.50\n24/12/2026,100.00,PAY,100.00\n").LastBalance);
        // One row alone can't set an opening, but what the bank says after it can be held against the account.
        Assert.Equal((95_50, new DateOnly(2026, 12, 25)), Parse("25/12/2026,-4.50,COFFEE,95.50\n").LastBalance);
        Assert.Null(Parse("25/12/2026,-4.50,COFFEE,95.50\nnonsense,1.00,PAY,100.00\n").LastBalance);
        Assert.Null(Parse("25/12/2026,-4.50,COFFEE,\n24/12/2026,100.00,PAY,\n").LastBalance);
        Assert.Null(Parse("25/12/2026,-4.50,COFFEE,99999999999999.00\n").LastBalance);
    }

    [Fact]
    public void Every_row_has_a_number_of_its_own_problems_included()
    {
        var file = Parse("25/12/2026,-1.00,\"ONE\nTWO\",\nnonsense,-2.00,THREE,\n24/12/2026,-3.00,FOUR,\n");

        Assert.Equal([1, 4], file.Rows.Select(r => r.Line));
        Assert.Equal(3, Assert.Single(file.Problems).Line);
    }

    [Fact]
    public void Reads_debit_and_credit_columns_under_a_header()
    {
        var file = Parse("Date,Description,Debit,Credit,Balance\n01/12/2026,PAY,,100.00,150.00\n02/12/2026,SHOP,30.00,,120.00\n03/12/2026,CAFE,-20.00,0.00,100.00\n", DebitCredit);

        Assert.Equal([10000L, -3000L, -2000L], file.Rows.Select(r => r.AmountCents));
        Assert.Equal(10000, file.ClosingBalanceCents);
        Assert.Equal(5000, file.ImpliedOpeningCents);
    }

    [Fact]
    public void Debit_and_credit_together_or_neither_is_a_problem()
    {
        var file = Parse("Date,Description,Debit,Credit\n01/12/2026,A,1.00,2.00\n01/12/2026,B,,\n01/12/2026,C,,3.00\n", DebitCredit);

        Assert.Equal([2, 3], file.Problems.Select(p => p.Line));
        Assert.Equal(300, Assert.Single(file.Rows).AmountCents);
    }

    [Fact]
    public void Quotes_may_hold_commas_quotes_and_line_breaks()
    {
        var file = Parse("25/12/2026,\"-1,234.50\",\"SHOP, \"\"THE\"\"\r\nCORNER\",\r\n26/12/2026,1.00,NEXT,\r\n");

        Assert.Equal("SHOP, \"THE\" CORNER", file.Rows[0].Description);
        Assert.Equal(-123450, file.Rows[0].AmountCents);
        Assert.Equal(3, file.Rows[1].Line);
    }

    [Fact]
    public void A_quote_never_closed_costs_one_row()
    {
        var file = Parse("25/12/2026,1.00,\"OPEN,\n26/12/2026,2.00,GOOD,\n");

        Assert.Equal(1, Assert.Single(file.Problems).Line);
        Assert.Equal("GOOD", Assert.Single(file.Rows).Description);
    }

    [Theory]
    [InlineData("$1,234.50", 123450)]
    [InlineData("(45.00)", -4500)]
    [InlineData("45.00 DR", -4500)]
    [InlineData("45.00 CR", 4500)]
    [InlineData("-$3", -300)]
    [InlineData("$-3", -300)]
    [InlineData("-45.00 DR", -4500)]
    [InlineData("45.00-", -4500)]
    [InlineData("+.5", 50)]
    [InlineData("1.5000", 150)]
    [InlineData("0.29", 29)]
    [InlineData("92233720368547758.07", long.MaxValue)]
    public void Amounts_are_read_exactly(string amount, long cents) =>
        Assert.Equal(cents, Assert.Single(Parse($"25/12/2026,\"{amount}\",X,").Rows).AmountCents);

    [Theory]
    [InlineData("1.005")]
    [InlineData("1,23")]
    [InlineData("12,34.00")]
    [InlineData("--3")]
    [InlineData("-3 CR")]
    [InlineData("1e5")]
    [InlineData("$")]
    [InlineData(".")]
    [InlineData("92233720368547758.08")]
    [InlineData("99999999999999999999999999")]
    public void An_amount_that_cannot_be_read_exactly_is_a_problem(string amount)
    {
        var file = Parse($"25/12/2026,\"{amount}\",SECRETSHOP,");

        Assert.Empty(file.Rows);
        var reason = Assert.Single(file.Problems).Reason;
        Assert.DoesNotContain("SECRETSHOP", reason);
        Assert.DoesNotContain(amount.Length > 1 ? amount : "SECRETSHOP", reason);
    }

    [Theory]
    [InlineData("03/04/2026", "dd/MM/yyyy", 4, 3)]
    [InlineData("3/4/2026", "dd/MM/yyyy", 4, 3)]
    [InlineData("03/04/2026", "MM/dd/yyyy", 3, 4)]
    [InlineData("3 Apr 26", "dd MMM yy", 4, 3)]
    [InlineData("20260403", "yyyyMMdd", 4, 3)]
    [InlineData("03/04/2026 14:30", "dd/MM/yyyy", 4, 3)]
    public void Dates_follow_the_mapping(string date, string format, int month, int day) =>
        Assert.Equal(new DateOnly(2026, month, day), Assert.Single(Parse($"{date},1.00,X,", Plain with { DateFormat = format }).Rows).Date);

    [Fact]
    public void Header_blank_lines_and_totals_do_not_stop_the_good_rows()
    {
        var file = Parse("Date,Amount,Description,Balance\n\n25/12/2026,1.00,GOOD,11.00\n,,,\n   \nTotal,1.00,,\n");

        Assert.Equal("GOOD", Assert.Single(file.Rows).Description);
        Assert.Equal([1, 6], file.Problems.Select(p => p.Line));
        Assert.False(file.Settles);
    }

    [Theory]
    [InlineData("01/12/2026,10.00,A,110.00\n02/12/2026,-5.00,B,105.00\n02/12/2026,20.00,C,125.00")]
    [InlineData("02/12/2026,20.00,C,125.00\n02/12/2026,-5.00,B,105.00\n01/12/2026,10.00,A,110.00")]
    public void Either_file_order_gives_the_same_balances(string text)
    {
        var file = Parse(text);

        Assert.Equal(12500, file.ClosingBalanceCents);
        Assert.Equal(10000, file.ImpliedOpeningCents);
    }

    [Theory]
    [InlineData("01/12/2026,10.00,A,110.00\n02/12/2026,-5.00,B,106.00")]
    [InlineData("01/12/2026,10.00,A,110.00\n02/12/2026,-5.00,B,")]
    [InlineData("01/12/2026,5.00,A,105.00\n01/12/2026,-5.00,B,100.00")] // follows both ways, with different answers
    [InlineData("01/12/2026,-92233720368547758.07,A,92233720368547758.07")]
    public void Balances_that_do_not_settle_the_question_are_left_out(string text)
    {
        var file = Parse(text);

        Assert.NotEmpty(file.Rows);
        Assert.Null(file.ClosingBalanceCents);
        Assert.Null(file.ImpliedOpeningCents);
    }

    [Theory]
    // A card's rows by the day of the purchase, while the balance runs by the day it was processed: C, A, B, E, D.
    [InlineData("05/12/2026,-7.00,E,-62.00\n04/12/2026,-8.00,D,-70.00\n03/12/2026,-20.00,C,-30.00\n02/12/2026,-15.00,B,-55.00\n01/12/2026,-10.00,A,-40.00", -7000L, -1000L)]
    [InlineData("01/12/2026,-10.00,A,-40.00\n02/12/2026,-15.00,B,-55.00\n03/12/2026,-20.00,C,-30.00\n04/12/2026,-8.00,D,-70.00\n05/12/2026,-7.00,E,-62.00", -7000L, -1000L)] // oldest first
    // A day's rows in no order, and one that comes back to where it began.
    [InlineData("03/12/2026,-5.00,E,85.00\n03/12/2026,-30.00,D,90.00\n02/12/2026,20.00,B,120.00\n02/12/2026,-20.00,C,100.00\n01/12/2026,20.00,A,120.00\n01/12/2026,-10.00,A,100.00", 8500L, 11000L)]
    public void Balances_are_followed_whatever_order_the_rows_are_in(string text, long closing, long opening)
    {
        var file = Parse(text);

        Assert.Equal((closing, opening), (file.ClosingBalanceCents, file.ImpliedOpeningCents));
        Assert.Equal(closing - opening, file.Rows.Sum(r => r.AmountCents));

        // The same with a debt shown as positive.
        var card = Parse(text.Replace("-", "~", StringComparison.Ordinal).Replace(",", ",-", StringComparison.Ordinal).Replace("-~", "", StringComparison.Ordinal)
            .Replace(",-A", ",A", StringComparison.Ordinal).Replace(",-B", ",B", StringComparison.Ordinal).Replace(",-C", ",C", StringComparison.Ordinal).Replace(",-D", ",D", StringComparison.Ordinal).Replace(",-E", ",E", StringComparison.Ordinal),
            Plain with { FlipSigns = true });
        Assert.Equal((closing, opening), (card.ClosingBalanceCents, card.ImpliedOpeningCents));
    }

    [Theory]
    [InlineData("05/12/2026,-10.00,E,85.00\n04/12/2026,-5.00,D,95.00\nnonsense,20.00,C,100.00\n02/12/2026,-30.00,B,80.00")] // a row in the middle can't be read
    [InlineData("05/12/2026,-10.00,E,85.00\n04/12/2026,-5.00,D,95.00\n02/12/2026,-30.00,B,")] // no balance on the first row
    [InlineData("05/12/2026,-10.00,E,\n04/12/2026,-5.00,D,95.00\n02/12/2026,-30.00,B,100.00")] // or on the last
    [InlineData("02/12/2026,-7.00,A,93.00\n02/12/2026,-5.00,C,98.00\n02/12/2026,10.00,B,103.00\n02/12/2026,2.00,D,100.00")] // it ends where it began, so any row could be the first
    [InlineData("01/12/2026,-50.00,A,-50.00\n02/12/2026,oops,B,-80.00\n03/12/2026,80.00,C,0.00")] // what is left joins up, and wrongly
    [InlineData("01/12/2026,-10.00,A,90.00\n03/12/2026,10.00,B,100.00")] // it ends where it began
    [InlineData("02/12/2026,-5.00,A,95.00")] // one row can't be checked against another
    [InlineData("02/12/2026,-5.00,A,-110.00\n01/12/2026,-5.00,B,-105.00")] // amounts all the same: owed, or in credit and the other way round
    public void Balances_that_could_begin_in_more_than_one_place_are_asked_for(string text)
    {
        var file = Parse(text);

        Assert.True(!file.Settles || (file.ClosingBalanceCents, file.ImpliedOpeningCents) == (null, null));
        var flipped = Parse(text, Plain with { FlipSigns = true });
        Assert.True(!flipped.Settles || (flipped.ClosingBalanceCents, flipped.ImpliedOpeningCents) == (null, null));
    }

    [Theory]
    [InlineData("02/12/2026,1.00,Interest,6.00", false, 600L, 500L)]
    [InlineData("02/12/2026,10.00,Shop,110.00", true, -11000L, -10000L)]
    public void One_rows_balance_can_check_an_account_but_not_set_it(string text, bool flip, long closing, long opening)
    {
        var file = Parse(text, Plain with { FlipSigns = flip });

        Assert.Equal((closing, opening, false), (file.ClosingBalanceCents, file.ImpliedOpeningCents, file.Settles));
    }

    [Theory]
    [InlineData("22/10/2026,10.00,Move,110.00\n22/11/2026,10.00,Move,120.00\n22/12/2026,10.00,Move,130.00", 13000L, 10000L)]
    [InlineData("22/12/2026,10.00,Move,130.00\n22/11/2026,10.00,Move,120.00\n22/10/2026,10.00,Move,110.00", 13000L, 10000L)]
    [InlineData("22/10/2026,-10.00,Shop,110.00\n22/11/2026,-10.00,Shop,120.00\n22/12/2026,-10.00,Shop,130.00", -13000L, -10000L)]
    [InlineData("01/12/2026,10.00,Move,110.00\n03/12/2026,10.00,Move,120.00", null, null)]
    public void Rows_all_of_one_amount_go_by_their_dates(string text, long? closing, long? opening)
    {
        var file = Parse(text, Plain);

        Assert.Equal((closing, opening), (file.ClosingBalanceCents, file.ImpliedOpeningCents));
    }

    [Fact]
    public void Flipping_signs_turns_a_cards_debt_negative()
    {
        var file = Parse("01/12/2026,10.00,A,110.00\n02/12/2026,5.00,B,115.00", Plain with { FlipSigns = true });

        Assert.Equal([-1000L, -500L], file.Rows.Select(r => r.AmountCents));
        Assert.Equal(-11500, file.ClosingBalanceCents);
        Assert.Equal(-10000, file.ImpliedOpeningCents);
    }

    [Fact]
    public void Reads_Windows_1252_and_a_UTF8_mark()
    {
        Assert.Equal("CAFÉ", Assert.Single(CsvParser.Parse(Encoding.Latin1.GetBytes("25/12/2026,1.00,CAFÉ,"), Plain).Rows).Description);
        Assert.Equal("CAFÉ", Assert.Single(CsvParser.Parse([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("25/12/2026,1.00,CAFÉ,")], Plain).Rows).Description);
    }

    [Fact]
    public void Descriptions_carry_no_account_numbers() =>
        Assert.Equal("Transfer 5678", Assert.Single(Parse("25/12/2026,1.00,Transfer  062-000 1234\u200B5678,").Rows).Description);

    [Fact]
    public void Limits_are_enforced()
    {
        Assert.Throws<ImportFileException>(() => CsvParser.Parse(new byte[5 * 1024 * 1024 + 1], Plain, null, ImportLimits.Of(new Chosen())));
        Assert.Throws<ImportFileException>(() => Parse("\n\n"));
        Assert.Throws<ImportFileException>(() => Parse("Date,Description,Debit,Credit\n", DebitCredit));

        var rows = string.Concat(Enumerable.Repeat("25/12/2026,1.00,X,\n", 20_000));
        Assert.Equal(20_000, Parse(rows).Rows.Count);
        Assert.Throws<ImportFileException>(() => Parse(rows + "25/12/2026,1.00,X,\n"));
    }

    [Fact]
    public void Hostile_shapes_end_quickly()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Single(Parse(new string(',', 4_000_000) + "x").Problems);
        Assert.NotEmpty(Parse(string.Concat(Enumerable.Repeat(new string('x', 230) + "\",\"\n", 20_000))).Problems);
        Assert.Single(Parse("25/12/2026,1.00," + new string('1', 5_000) + ",").Rows);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void A_mapping_that_does_not_fit_gives_problems_not_a_crash() =>
        Assert.Single(Parse("25/12/2026,1.00,X", new CsvMapping(false, 9, -1, null, null, null, 99, "", false)).Problems);

    private static ParsedFile ReadGuessed(string text)
    {
        var content = Encoding.UTF8.GetBytes(text);
        return ImportReader.Read(ImportFormat.Csv, content, CsvMappingGuesser.Guess(content), new(2026, 12, 28));
    }

    [Theory]
    [InlineData("Date,Description,Amount,Currency\n01/12/2026,Coffee,-4.50,USD\n02/12/2026,Tea,-3.00,usd\n")]
    [InlineData("Date,Description,Amount (USD),Balance (USD)\n01/12/2026,Coffee,-4.50,10.00\n")]
    [InlineData("Date,Description,Debit USD,Credit USD\n01/12/2026,Coffee,4.50,\n02/12/2026,Pay,,5.00\n")]
    [InlineData("Account Number,12345678\nCurrency,USD\nDate,Description,Amount\n01/12/2026,Coffee,-4.50\n")]
    [InlineData("Currency: USD\nDate,Description,Amount\n01/12/2026,Coffee,-4.50\n")]
    public void A_file_that_says_another_currency_is_refused(string text) =>
        Assert.Equal("This file is in USD. Prospera only keeps Australian dollars.", Assert.Throws<ImportFileException>(() => ReadGuessed(text)).Message);

    [Theory]
    [InlineData("Date,Description,Amount,Currency\n01/12/2026,Coffee,-4.50,AUD\n02/12/2026,Tea,-3.00,\n")]
    [InlineData("Date,Description,Amount (AUD),Original amount (USD),Original currency\n01/12/2026,Coffee,-4.50,-3.00,USD\n02/12/2026,Tea,-3.00,-2.00,USD\n")]
    [InlineData("Currency,AUD\nDate,Description,Amount\n01/12/2026,Coffee,-4.50\n02/12/2026,USD CASH,-3.00\n")]
    [InlineData("Date,Description,Amount inc\n01/12/2026,Coffee,-4.50\n02/12/2026,Tea,-3.00\n")]
    public void One_in_Australian_dollars_is_read(string text)
    {
        var file = ReadGuessed(text);
        Assert.Equal((2, 0), (file.Rows.Count, file.Problems.Count));
        Assert.Equal(-750, file.Rows.Sum(r => r.AmountCents));
    }

    [Fact]
    public void A_row_in_another_currency_among_others_is_a_problem()
    {
        var file = ReadGuessed("Date,Description,Amount,Currency\n01/12/2026,Coffee,-4.50,USD\n02/12/2026,Tea,-3.00,AUD\n03/12/2026,Cake,-2.00,US dollars\n");
        Assert.Equal(-300, Assert.Single(file.Rows).AmountCents);
        Assert.Equal([(2, "The amount is in USD, not Australian dollars."), (4, "The amount is in a currency other than Australian dollars.")], file.Problems.Select(p => (p.Line, p.Reason)));
    }

    /// <summary>Spaces and then a letter, and then nothing but quotes: each quote once looked through all the spaces again.</summary>
    [Fact]
    public void Quotes_after_many_spaces_are_read_in_one_pass()
    {
        var line = new string(' ', 5_000) + "x" + new string('"', 4_900) + "\n";
        var text = string.Concat(Enumerable.Repeat(line, 500));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(500, CsvReader.Read(text).Count());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1.5), $"{clock.Elapsed}");
    }

    /// <summary>Finding the account looks at every row, so it is what has to stop.</summary>
    [Fact]
    public void Finding_the_account_stops_at_the_limit()
    {
        const string Head = "Date,Amount,Description\n", Row = "25/12/2026,1.00,X\n";
        Assert.Single(CsvAccount.ReadAll(Encoding.UTF8.GetBytes(Head + string.Concat(Enumerable.Repeat(Row, 20_000)))));
        var many = Encoding.UTF8.GetBytes(Head + string.Concat(Enumerable.Repeat(Row, 200_000)));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("The file has more than 20,000 rows. Export a shorter period.", Assert.Throws<ImportFileException>(() => CsvAccount.ReadAll(many)).Message);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40_000_000);
    }
}
