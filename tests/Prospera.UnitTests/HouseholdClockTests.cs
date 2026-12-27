using Microsoft.Extensions.Configuration;
using Prospera.Server.Infrastructure;

namespace Prospera.UnitTests;

public class HouseholdClockTests
{
    [Theory]
    [InlineData(null, "2026-12-25T13:59:59Z", "2026-12-25")] // Brisbane, as in the rest of Foyer: UTC+10 all year
    [InlineData(null, "2026-12-25T14:00:00Z", "2026-12-26")]
    [InlineData("Australia/Sydney", "2026-12-25T12:59:59Z", "2026-12-25")] // UTC+11 in summer
    [InlineData("Australia/Sydney", "2026-12-25T13:00:00Z", "2026-12-26")]
    [InlineData("Australia/Perth", "2026-12-25T15:59:59Z", "2026-12-25")]
    public void Today_is_the_date_where_the_household_lives(string? zone, string now, string expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Home:TimeZone", zone)]).Build();

        var today = new HouseholdClock(new FixedClock(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)), configuration).Today();

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), today);
    }

    [Fact]
    public void A_zone_changed_while_running_counts_at_once()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Home:TimeZone", "Australia/Brisbane")]).Build();
        var clock = new HouseholdClock(new FixedClock(new(2026, 12, 25, 13, 30, 0, TimeSpan.Zero)), configuration);
        Assert.Equal((new DateOnly(2026, 12, 25), "Australia/Brisbane"), (clock.Today(), clock.ZoneId));

        configuration["Home:TimeZone"] = "Australia/Sydney";

        Assert.Equal((new DateOnly(2026, 12, 26), "Australia/Sydney"), (clock.Today(), clock.ZoneId));
        Assert.Equal(new DateTime(2026, 12, 26, 0, 30, 0), clock.Local(new(2026, 12, 25, 13, 30, 0, TimeSpan.Zero)));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
