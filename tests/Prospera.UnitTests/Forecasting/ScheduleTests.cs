using Prospera.Forecasting;

namespace Prospera.UnitTests.Forecasting;

public class ScheduleTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    [Fact]
    public void Monthly_keeps_to_the_end_of_short_months() =>
        Assert.Equal([D(2027, 1, 31), D(2027, 2, 28), D(2027, 3, 31), D(2027, 4, 30)],
            new Schedule(Frequency.Monthly, D(2027, 1, 31)).Between(D(2027, 1, 1), D(2027, 4, 30)));

    [Fact]
    public void Yearly_from_a_leap_day_returns_to_it() =>
        Assert.Equal([D(2029, 2, 28), D(2030, 2, 28), D(2031, 2, 28), D(2032, 2, 29)],
            new Schedule(Frequency.Yearly, D(2028, 2, 29)).Between(D(2028, 3, 1), D(2032, 12, 31)));

    [Fact]
    public void Fortnightly() =>
        Assert.Equal([D(2027, 1, 7), D(2027, 1, 21)], new Schedule(Frequency.Fortnightly, D(2027, 1, 7)).Between(D(2027, 1, 1), D(2027, 1, 31)));

    [Fact]
    public void Quarterly() =>
        Assert.Equal([D(2027, 3, 3), D(2027, 6, 3), D(2027, 9, 3)],
            new Schedule(Frequency.Quarterly, D(2026, 12, 3)).Between(D(2026, 12, 4), D(2027, 9, 3)));

    [Fact]
    public void Last_is_inclusive()
    {
        var schedule = new Schedule(Frequency.Weekly, D(2027, 1, 1), D(2027, 1, 15));

        Assert.Equal([D(2027, 1, 1), D(2027, 1, 8), D(2027, 1, 15)], schedule.Between(D(2026, 1, 1), D(2028, 1, 1)));
        Assert.Equal(3, schedule.CountBetween(D(2026, 1, 1), D(2028, 1, 1)));
        Assert.Null(schedule.NextAfter(D(2027, 1, 15)));
    }

    [Fact]
    public void Once_gives_its_date_only()
    {
        var once = new Schedule(Frequency.Once, D(2027, 5, 5));

        Assert.Equal([D(2027, 5, 5)], once.Between(D(2020, 1, 1), D(2040, 1, 1)));
        Assert.Empty(once.Between(D(2027, 5, 6), D(2040, 1, 1)));
        Assert.Equal(D(2027, 5, 5), once.NextAfter(D(2027, 5, 4)));
        Assert.Null(once.NextAfter(D(2027, 5, 5)));
    }

    [Theory]
    [InlineData(Frequency.Once, 0)]
    [InlineData(Frequency.Weekly, 52)]
    [InlineData(Frequency.Fortnightly, 26)]
    [InlineData(Frequency.FourWeekly, 13)]
    [InlineData(Frequency.Monthly, 12)]
    [InlineData(Frequency.Quarterly, 4)]
    [InlineData(Frequency.HalfYearly, 2)]
    [InlineData(Frequency.Yearly, 1)]
    public void Times_a_year(Frequency frequency, int expected) => Assert.Equal(expected, new Schedule(frequency, D(2027, 1, 1)).PerYear);

    [Fact]
    public void Count_of_a_thirty_year_loan() =>
        Assert.Equal(360, new Schedule(Frequency.Monthly, D(2027, 2, 1)).CountBetween(D(2027, 1, 1), D(2057, 1, 1)));

    [Fact]
    public void Count_and_next_agree_with_the_dates()
    {
        foreach (var frequency in Enum.GetValues<Frequency>())
        {
            var schedule = new Schedule(frequency, D(2024, 1, 31), D(2030, 6, 30));
            var dates = schedule.Between(DateOnly.MinValue, DateOnly.MaxValue).ToList();
            for (var day = D(2023, 12, 25); day < D(2031, 1, 1); day = day.AddDays(13))
            {
                Assert.Equal(dates.Count(d => d >= day), schedule.CountBetween(day, DateOnly.MaxValue));
                Assert.Equal(dates.Where(d => d > day).Select(d => (DateOnly?)d).FirstOrDefault(), schedule.NextAfter(day));
            }
        }
    }

    [Fact]
    public void The_end_of_the_calendar_and_a_backwards_period_are_not_errors()
    {
        foreach (var frequency in Enum.GetValues<Frequency>())
        {
            Assert.Single(new Schedule(frequency, DateOnly.MaxValue).Between(D(2027, 1, 1), DateOnly.MaxValue));
            Assert.Empty(new Schedule(frequency, D(2027, 1, 1)).Between(D(2028, 1, 1), D(2027, 1, 1)));
            Assert.Equal(0, new Schedule(frequency, D(2027, 1, 1)).CountBetween(D(2028, 1, 1), D(2027, 1, 1)));
        }
    }

    [Fact]
    public void A_later_part_of_a_schedule_keeps_its_dates()
    {
        var whole = new Schedule(Frequency.Monthly, D(2027, 1, 31), D(2027, 6, 30));
        var part = whole with { Starting = D(2027, 2, 10) };

        Assert.Equal([D(2027, 2, 28), D(2027, 3, 31), D(2027, 4, 30), D(2027, 5, 31), D(2027, 6, 30)], part.Between(DateOnly.MinValue, DateOnly.MaxValue));
        Assert.Equal((D(2027, 2, 28), D(2027, 3, 31)), (part.NextAfter(DateOnly.MinValue), part.NextAfter(D(2027, 2, 28))));
        Assert.Equal((5, 0), (part.CountBetween(DateOnly.MinValue, DateOnly.MaxValue), part.CountBetween(DateOnly.MinValue, D(2027, 2, 1))));
        Assert.Null((whole with { Starting = D(2027, 7, 1) }).NextAfter(D(2027, 1, 1)));
    }
}
