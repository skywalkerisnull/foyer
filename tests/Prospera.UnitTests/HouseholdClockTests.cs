using Microsoft.Extensions.Configuration;
using Prospera.Server.Infrastructure;

namespace Prospera.UnitTests;

public class HouseholdClockTests
{
    [Theory]
    [InlineData(null, "2026-12-25T12:59:59Z", "2026-12-25")] // Sydney, UTC+11 in summer
    [InlineData(null, "2026-12-25T13:00:00Z", "2026-12-26")]
    [InlineData(null, "2026-06-30T13:59:59Z", "2026-06-30")] // UTC+10 in winter
    [InlineData(null, "2026-06-30T14:00:00Z", "2026-07-01")]
    [InlineData("Australia/Perth", "2026-12-25T15:59:59Z", "2026-12-25")]
    public void Today_is_the_date_where_the_household_lives(string? zone, string now, string expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Household:TimeZone", zone)]).Build();

        var today = new HouseholdClock(new FixedClock(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)), configuration).Today();

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), today);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
