using System.Text;
using Prospera.Server.Holdings.Reports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Holdings;

/// <summary>An invented report in the layout of nabtrade's.</summary>
public sealed class ReportFileTests
{
    internal static byte[] Sample => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Holdings", "Samples", "nabtrade-invented.xls"));

    [Fact]
    public void Holdings_are_read_to_the_footnote()
    {
        var report = ReportFile.Read(Sample);
        Assert.Equal(
        [
            new(3, "NT0000001-001", "KSM", "KESTREL MINING LTD", 15_000_000_000, 12_340_000, new(2026, 12, 24), 10_199_500),
            new(4, "NT0000001-001", "WBI", "WATTLE BROAD INDEX ETF", 8_050_000_000, 45_678_901, new(2026, 12, 24), 40_000_000),
            new(5, "NT0000001-001", "OGB", "OLD GUM BANK", 20_000_000_000, 3_005_000, new(2026, 12, 24), 2_500_000),
        ], report.Holdings);
        Assert.Empty(report.Unreadable);
    }

    [Fact]
    public void Trades_are_read_without_their_signs()
    {
        var trades = ReportFile.Read(Sample).Trades;
        Assert.Equal(4, trades.Count);
        Assert.Equal(new(3, "NT0000001-001", "KSM", "KESTREL MINING LTD", new(2026, 3, 2), "Buy", "N100001", 20_000_000_000, false, 10_000_000, 200_000, 1_495, 201_495), trades[0]);
        Assert.Equal((5_000_000_000, true, 57_500L, 1_500L, 56_000L), (trades[1].UnitsE8, trades[1].IsMinus, trades[1].ValueCents, trades[1].BrokerageCents, trades[1].SettledCents));
        // A number typed as a number is a reference all the same, and what isn't there is said to be missing.
        Assert.Equal((null, 50_000_000, null), (trades[2].Reference, trades[2].UnitsE8, trades[2].SettledCents));
        Assert.Equal("100003", trades[3].Reference);
    }

    [Fact]
    public void What_does_not_come_in_is_counted()
    {
        var report = ReportFile.Read(Sample);
        Assert.Equal((2, 1), (report.Elsewhere, report.IncomeRows));
    }

    /// <summary>The sample with some text put in place of other text of the same length, so that nothing else in the file moves.</summary>
    private static byte[] Changed(string from, string to)
    {
        var content = Sample;
        var at = content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(from));
        Assert.True(at > 0 && from.Length == to.Length);
        Encoding.ASCII.GetBytes(to).CopyTo(content, at);
        return content;
    }

    [Fact]
    public void A_row_below_one_without_a_code_is_said_to_be_unread()
    {
        var report = ReportFile.Read(Changed("WBI.ASX", "       "));
        Assert.Equal(["KSM"], report.Holdings.Select(h => h.Code));
        Assert.Equal(["Domestic Holdings, row 5"], report.Unreadable);
        // OGB isn't sold: nobody knows how much there is.
        Assert.False(report.HasAllHoldings);
        Assert.True(ReportFile.Read(Sample).HasAllHoldings);
    }

    /// <summary>nabtrade gives some funds another ending than ".ASX" on the same sheet. They are securities like the rest.</summary>
    [Theory]
    [InlineData("AXW")]
    [InlineData("CXA")]
    public void Any_market_of_the_domestic_sheets_comes_in(string market)
    {
        var report = ReportFile.Read(Changed("WBI.ASX", "WBI." + market));
        Assert.Equal(["KSM", "WBI", "OGB"], report.Holdings.Select(h => h.Code));
        Assert.Equal((2, 0), (report.Elsewhere, report.Unreadable.Count));
    }

    [Theory]
    [InlineData("WATTLE ETF X WATTLE ETF", "WATTLE ETF X WATTLE ETF")]
    [InlineData("WATTLE ETF WATTLE ETF", "WATTLE ETF")]
    [InlineData("OLD GUM", "OLD GUM")]
    [InlineData("", "")]
    public void A_name_written_twice_over_is_read_once(string written, string name) => Assert.Equal(name, ReportFile.Name(written));

    [Fact]
    public void Control_characters_are_taken_out() => Assert.Equal("KESTREL MINING LTD", ReportFile.OneLine(" KESTREL\u0001 MIN\u200bING\r\nLTD\u0007"));

    [Fact]
    public void A_reference_that_different_trades_share_is_none()
    {
        var trades = ReportFile.Read(Sample).Trades;
        var shared = ReportFile.OwnReferences([.. trades.Select(t => t with { Reference = "0" })]);
        Assert.All(shared, t => Assert.Null(t.Reference));
        // One row twice is one trade's reference still.
        Assert.All(ReportFile.OwnReferences([trades[0], trades[0] with { Row = 9 }]), t => Assert.Equal("N100001", t.Reference));
    }

    [Theory]
    [InlineData(10.1995, 6, 10_199_500)]
    [InlineData(0.1 + 0.2, 2, 30)]
    [InlineData(1.005, 2, 101)]
    [InlineData(-2014.95, 2, -201_495)]
    [InlineData(0.00000001, 8, 1)]
    [InlineData(double.NaN, 2, null)]
    [InlineData(1e300, 2, null)]
    public void A_number_in_floating_point_becomes_a_whole_one(double cell, int places, int? expected) => Assert.Equal(expected, ReportFile.Number(cell, places));

    [Theory]
    [InlineData("$1,234.50", 123_450)]
    [InlineData("(12.00)", -1_200)]
    [InlineData("n/a", null)]
    [InlineData("", null)]
    [InlineData("1.2.3", null)]
    public void A_number_that_is_text_is_read_too(string cell, int? expected) => Assert.Equal(expected, ReportFile.Number(cell, 2));

    /// <summary>Whatever is cut off or changed, a person is told and nothing else escapes.</summary>
    [Fact]
    public void A_damaged_file_is_refused_or_read_and_never_fails_another_way()
    {
        var whole = Sample;
        var random = new Random(28);
        var slow = new List<string>();
        for (var i = 0; i < 400; i++)
        {
            var damaged = i % 4 == 0 ? whole[..random.Next(8, whole.Length)] : [.. whole];
            for (var j = 0; j < 1 + i % 5; j++) damaged[random.Next(8, damaged.Length)] = (byte)random.Next(256);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                ReportFile.Read(damaged);
            }
            catch (ImportFileException)
            {
                // said in words
            }

            // One that goes on and on, not one that waits its turn on a busy machine: the slowest takes about a second by itself.
            if (watch.ElapsedMilliseconds > 30_000) slow.Add($"{i}: {watch.ElapsedMilliseconds} ms");
        }

        Assert.True(slow.Count == 0, string.Join(", ", slow));
    }

    /// <summary>A few hundred damaged files don't fail in every way there is.</summary>
    [Fact]
    public void However_the_reader_fails_a_person_is_told_the_same()
    {
        foreach (var failure in new Exception[] { new System.Security.Cryptography.CryptographicException("x"), new ArithmeticException("x"), new OutOfMemoryException("x"), new InvalidDataException("x") })
        {
            Assert.Equal("The Excel file can't be read. It may be damaged or have a password.", Assert.Throws<ImportFileException>(() => ReportFile.OrDamaged<int>(() => throw failure)).Message);
        }

        // What is said already stays as it is.
        Assert.Equal("Too long.", Assert.Throws<ImportFileException>(() => ReportFile.OrDamaged<int>(() => throw new ImportFileException("Too long."))).Message);
    }

    [Fact]
    public void A_trade_in_another_currency_leaves_its_security_not_all_read()
    {
        Assert.Empty(ReportFile.Read(Sample).CodesNotAllRead);
        // Every trade in the file has the one text. A heading has it too, in brackets.
        var content = Sample;
        var at = content.AsSpan().IndexOf("AUD"u8);
        while (content[at - 1] == '(') at += 3 + content.AsSpan(at + 3).IndexOf("AUD"u8);
        "NZD"u8.CopyTo(content.AsSpan(at));
        var report = ReportFile.Read(content);
        Assert.Empty(report.Trades);
        Assert.Equal(["KSM", "WBI"], report.CodesNotAllRead.Order());
    }

    [Fact]
    public void At_most_fifty_sheets_are_gone_through_and_only_those_that_are_used_are_read()
    {
        var (reader, book) = Book.Of(50);
        Assert.Equal(["Domestic Holdings"], ReportFile.Sheets(reader).Keys);
        Assert.Equal([50], book.Opened);
        Assert.Throws<ImportFileException>(() => ReportFile.Sheets(Book.Of(51).Reader));
    }

    /// <summary>A workbook of one-row sheets, of which only the last has a name that is used.</summary>
    public class Book : System.Reflection.DispatchProxy
    {
        private int sheets, at = 1;

        public List<int> Opened { get; } = [];

        internal static (ExcelDataReader.IExcelDataReader Reader, Book Book) Of(int sheets)
        {
            var reader = Create<ExcelDataReader.IExcelDataReader, Book>();
            var book = (Book)(object)reader;
            book.sheets = sheets;
            return (reader, book);
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case "get_Name": return at == sheets ? "Domestic Holdings" : $"Other {at}";
                case "get_FieldCount": return 1;
                case "GetValue": return "x";
                case "NextResult": return ++at <= sheets;
                case "Read":
                    if (Opened.Contains(at)) return false;
                    Opened.Add(at);
                    return true;
                default: throw new NotSupportedException(targetMethod.Name);
            }
        }
    }

    [Fact]
    public void Another_file_is_not_a_report()
    {
        Assert.False(ReportFile.IsOldExcel(Encoding.ASCII.GetBytes("Date,Amount\n")));
        Assert.True(ReportFile.IsOldExcel(Sample));
    }
}
