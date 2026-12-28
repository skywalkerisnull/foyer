using Mise.Server.Plans;

namespace Mise.UnitTests;

public class WeeksTests
{
    [Theory]
    [InlineData("2026-12-19", "2026-12-19")] // Saturday
    [InlineData("2026-12-20", "2026-12-19")] // Sunday
    [InlineData("2026-12-25", "2026-12-19")] // Friday
    [InlineData("2026-12-26", "2026-12-26")] // next Saturday
    [InlineData("2027-01-01", "2026-12-26")] // across the year boundary
    [InlineData("2026-12-27", "2026-12-21", DayOfWeek.Monday)]
    [InlineData("2026-12-28", "2026-12-28", DayOfWeek.Monday)]
    [InlineData("2026-12-27", "2026-12-27", DayOfWeek.Sunday)]
    public void A_week_starts_on_the_homes_day(string date, string expected, DayOfWeek starts = DayOfWeek.Saturday)
    {
        Assert.True(Weeks.TryParse(date, out var d));
        Assert.Equal(expected, Weeks.ToText(Weeks.StartOf(d, starts)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("19/12/2026")]
    [InlineData("2026-13-01")]
    [InlineData("next week")]
    public void Only_iso_dates_parse(string text) => Assert.False(Weeks.TryParse(text, out _));

    [Fact]
    public void A_week_has_seven_days_saturday_to_friday()
    {
        Weeks.TryParse("2026-12-19", out var start);
        var days = Weeks.Days(start).ToList();
        Assert.Equal(7, days.Count);
        Assert.Equal(DayOfWeek.Saturday, days[0].DayOfWeek);
        Assert.Equal(DayOfWeek.Friday, days[^1].DayOfWeek);
    }
}
