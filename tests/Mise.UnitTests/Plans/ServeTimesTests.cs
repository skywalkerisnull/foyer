using System.Globalization;
using Mise.Server.Plans;

namespace Mise.UnitTests.Plans;

/// <summary>The moment a meal is at when the clocks change that day. The phone's own sums are held to the same in CookCalculatorTests, which needs a browser.</summary>
public class ServeTimesTests
{
    [Theory]
    [InlineData("Australia/Sydney", "2026-10-03", "18:00", 10)]
    [InlineData("Australia/Sydney", "2026-10-04", "18:00", 11)]
    [InlineData("Australia/Sydney", "2026-10-04", "02:30", 10)] // doesn't come: half past three
    [InlineData("Australia/Sydney", "2027-04-03", "18:00", 11)]
    [InlineData("Australia/Sydney", "2027-04-04", "02:30", 10)] // comes twice: the second
    [InlineData("America/New_York", "2026-03-08", "05:00", -4)]
    [InlineData("America/New_York", "2026-03-08", "02:30", -5)]
    [InlineData("America/New_York", "2026-11-01", "01:30", -5)]
    [InlineData("Pacific/Auckland", "2026-09-26", "18:00", 12)]
    [InlineData("Australia/Brisbane", "2026-10-03", "18:00", 10)]
    public void A_meal_is_by_the_clock_that_holds_then(string zone, string date, string time, int ahead)
    {
        var day = DateOnly.Parse(date, CultureInfo.InvariantCulture);
        var at = TimeOnly.Parse(time, CultureInfo.InvariantCulture);
        Assert.Equal(new DateTimeOffset(day.ToDateTime(at), TimeSpan.FromHours(ahead)), ServeTimes.At(day, at, TimeZoneInfo.FindSystemTimeZoneById(zone)));
    }
}
