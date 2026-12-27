using Prospera.Contracts.V1;
using Prospera.Server.Holdings;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public sealed class PriceLinesTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static readonly Security[] Known = [new() { Id = "a", Code = "TSAU1", PastCodes = { "OLD1" } }, new() { Id = "b", Code = "KSTR1" }];

    private static PriceLine One(string text) => Assert.Single(PriceLines.Read(text, Known, Today, Today));

    [Theory]
    [InlineData("TSAU1, 24/12/2026, 98.765", "2026-12-24", 98_765_000)]
    [InlineData("tsau1\t2026-12-24\t$1,098.5", "2026-12-24", 1_098_500_000)]
    [InlineData("OLD1;24 Dec 2026;0.45", "2026-12-24", 450_000)]
    [InlineData("TSAU1, 98.765", "2026-12-28", 98_765_000)]
    public void A_line_is_a_code_a_date_and_a_price(string text, string date, long micros)
    {
        var line = One(text);
        Assert.Equal((null, "a", DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), micros), (line.Problem, line.Security?.Id, line.Date, line.Micros));
    }

    [Theory]
    [InlineData("TSAU1")]
    [InlineData("NOPE, 1.00")]
    [InlineData("TSAU1, 29/12/2026, 1.00")]
    [InlineData("TSAU1, 31/02/2026, 1.00")]
    [InlineData("TSAU1, 24/12/2026, -1.00")]
    [InlineData("Code, Date, Price")]
    public void Any_other_says_why(string text) => Assert.NotNull(One(text).Problem);

    [Fact]
    public void The_same_day_twice_is_taken_once() =>
        Assert.Equal([true, false, true], PriceLines.Read("TSAU1,1\r\nTSAU1,2\r\n\r\nKSTR1,3", Known, Today, Today).Select(l => l.Problem is null));

    [Fact]
    public void A_chart_has_days_then_weeks_then_months()
    {
        var month = HoldingHistory.Dates(new(2026, 11, 28), Today);
        Assert.Equal((31, new DateOnly(2026, 11, 28), Today), (month.Count, month[0], month[^1]));
        // 365 days back from today by sevens is 52 weeks and a day, so the first day is one more.
        var year = HoldingHistory.Dates(new(2025, 12, 28), Today);
        Assert.Equal((54, new DateOnly(2025, 12, 28), new DateOnly(2025, 12, 29)), (year.Count, year[0], year[1]));
        Assert.Equal([new(2025, 6, 10), new(2025, 6, 30), new(2025, 7, 31)], HoldingHistory.Dates(new(2025, 6, 10), Today).Take(3));
    }

    [Theory]
    [InlineData("2026-06-30", 2025)]
    [InlineData("2026-07-01", 2026)]
    public void A_financial_year_starts_from_the_end_of_june(string today, int from) =>
        Assert.Equal(new DateOnly(from, 6, 30), HoldingHistory.StartOf(HoldingPeriod.FinancialYear, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));
}
