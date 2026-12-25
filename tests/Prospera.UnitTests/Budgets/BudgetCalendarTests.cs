using Prospera.Server.Budgets;

namespace Prospera.UnitTests.Budgets;

/// <summary>Expected values are printed by docs/superpowers/plans/2026-12-26-budget-figures.py or worked out by hand.</summary>
public class BudgetCalendarTests
{
    private static readonly DateOnly Monday = new(2026, 12, 21);

    [Theory]
    [InlineData("2026-12-25", "2026-12-21")]
    [InlineData("2026-12-21", "2026-12-21")]
    [InlineData("2027-01-03", "2026-12-28")]
    [InlineData("0001-01-01", "0001-01-01")]
    public void A_week_starts_on_its_monday(string day, string monday) => Assert.Equal(DateOnly.Parse(monday), BudgetCalendar.WeekStart(DateOnly.Parse(day)));

    [Theory]
    [InlineData(9000, new long[] { 1285, 1286, 1286, 1285, 1286, 1286, 1286 })]
    [InlineData(10189, new long[] { 1455, 1456, 1455, 1456, 1455, 1456, 1456 })]
    [InlineData(1, new long[] { 0, 0, 0, 0, 0, 0, 1 })]
    [InlineData(28000, new long[] { 4000, 4000, 4000, 4000, 4000, 4000, 4000 })]
    [InlineData(0, new long[] { 0, 0, 0, 0, 0, 0, 0 })]
    public void Day_parts_total_the_week(long weekly, long[] parts)
    {
        Assert.Equal(parts, Enumerable.Range(0, 7).Select(k => BudgetCalendar.DayPart(weekly, Monday.AddDays(k))));
        Assert.Equal(weekly, parts.Sum());
        Assert.Equal(weekly, BudgetCalendar.PartsBetween(weekly, Monday, Monday.AddDays(6)));
    }

    [Theory]
    [InlineData(9000, 39857)]
    [InlineData(28000, 124000)]
    [InlineData(10189, 45123)]
    [InlineData(10000, 44286)]
    public void A_month_is_the_sum_of_its_days(long weekly, long december) =>
        Assert.Equal(december, BudgetCalendar.PartsBetween(weekly, new(2026, 12, 1), new(2026, 12, 31)));

    [Fact]
    public void Twelve_months_total_the_year()
    {
        var months = Enumerable.Range(1, 12).Sum(m =>
        {
            var (first, last) = BudgetCalendar.MonthOf(new(2026, m, 15));
            return BudgetCalendar.PartsBetween(9000, first, last);
        });

        Assert.Equal(469285, months);
        Assert.Equal(469285, BudgetCalendar.PartsBetween(9000, new(2026, 1, 1), new(2026, 12, 31)));
    }

    [Fact]
    public void Parts_of_no_days_are_nothing() => Assert.Equal(0, BudgetCalendar.PartsBetween(9000, Monday, Monday.AddDays(-1)));

    [Fact]
    public void The_largest_amount_fits_over_the_longest_time()
    {
        // 521,722 whole weeks and the first five days of another, from a Monday to 31 December 9999.
        var days = DateOnly.MaxValue.DayNumber + 1;
        Assert.Equal((521_722, 5), (days / 7, days % 7));
        Assert.Equal(521_722 * 10_000_000_000_000 + 7_142_857_142_857, BudgetCalendar.PartsBetween(10_000_000_000_000, DateOnly.MinValue, DateOnly.MaxValue));
    }

    [Fact]
    public void A_month_ends_on_its_last_day()
    {
        Assert.Equal((new DateOnly(2028, 2, 1), new DateOnly(2028, 2, 29)), BudgetCalendar.MonthOf(new(2028, 2, 29)));
        Assert.Equal((new DateOnly(9999, 12, 1), DateOnly.MaxValue), BudgetCalendar.MonthOf(DateOnly.MaxValue));
    }

    [Theory]
    [InlineData(52000, 4, true, 4000)]
    [InlineData(8900, 12, true, 2054)]
    [InlineData(215000, 1, true, 4135)]
    [InlineData(230000, 26, false, 115000)]
    [InlineData(600334, 12, false, 138538)]
    [InlineData(8900, 12, false, 2053)]
    [InlineData(10_000_000_000_000, 52, true, 10_000_000_000_000)]
    public void A_weekly_equivalent_errs_towards_caution(long cents, int perYear, bool moneyOut, long weekly) =>
        Assert.Equal(weekly, BudgetCalendar.WeeklyEquivalent(cents, perYear, moneyOut));
}
