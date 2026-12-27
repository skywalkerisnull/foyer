using System.Globalization;
using System.Security.Claims;
using Foyer;
using Microsoft.AspNetCore.Http;
using Prospera.Server.Infrastructure;

namespace Prospera.UnitTests;

public class HouseholdClockTests
{
    [Theory]
    [InlineData("Australia/Brisbane", "2026-12-25T13:59:59Z", "2026-12-25")] // UTC+10 all year
    [InlineData("Australia/Brisbane", "2026-12-25T14:00:00Z", "2026-12-26")]
    [InlineData("Australia/Sydney", "2026-12-25T12:59:59Z", "2026-12-25")] // UTC+11 in summer
    [InlineData("Australia/Sydney", "2026-12-25T13:00:00Z", "2026-12-26")]
    [InlineData("Australia/Sydney", "2027-04-03T13:00:00Z", "2027-04-04")] // still UTC+11 as the day it ends begins
    [InlineData("Australia/Sydney", "2027-04-04T13:59:59Z", "2027-04-04")] // UTC+10 by that night: the day has 25 hours
    [InlineData("Australia/Sydney", "2027-04-04T14:00:00Z", "2027-04-05")]
    [InlineData("Australia/Perth", "2026-12-25T15:59:59Z", "2026-12-25")]
    public void Today_is_the_date_where_the_household_lives(string zone, string now, string expected) =>
        Assert.Equal(Day(expected), new HouseholdClock(new FixedClock(At(now)), new SetZones(zone)).Today());

    [Fact]
    public void A_zone_changed_while_running_counts_at_once()
    {
        var zones = new SetZones("Australia/Brisbane");
        var clock = new HouseholdClock(new FixedClock(new(2026, 12, 25, 13, 30, 0, TimeSpan.Zero)), zones);
        Assert.Equal((new DateOnly(2026, 12, 25), "Australia/Brisbane"), (clock.Today(), clock.ZoneId));

        zones.Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");

        Assert.Equal((new DateOnly(2026, 12, 26), "Australia/Sydney"), (clock.Today(), clock.ZoneId));
        Assert.Equal(new DateTime(2026, 12, 26, 0, 30, 0), clock.Local(new(2026, 12, 25, 13, 30, 0, TimeSpan.Zero)));
    }

    /// <summary>What they may enter goes up to the later of the two dates, and what a bill says goes by the bill's zone when it has one.</summary>
    [Theory]
    [InlineData("Pacific/Auckland", "2026-12-25T11:30:00Z", "2026-12-25", "2026-12-26", "2026-12-26")]
    [InlineData("Europe/London", "2026-12-25T15:00:00Z", "2026-12-26", "2026-12-25", "2026-12-26")]
    [InlineData("Australia/Brisbane", "2026-12-25T15:00:00Z", "2026-12-26", "2026-12-26", "2026-12-26")]
    public async Task A_person_has_a_date_of_their_own(string zone, string now, string home, string own, string latest)
    {
        var zones = new SetZones("Australia/Brisbane") { Own = TimeZoneInfo.FindSystemTimeZoneById(zone) };
        var household = new HouseholdClock(new FixedClock(At(now)), zones);
        var person = new PersonClock(household, zones, new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        Assert.Equal(Day(home), person.Today); // before it is known whose it is
        await person.FindAsync(TestContext.Current.CancellationToken);

        Assert.Equal((Day(home), Day(own), Day(latest)), (household.Today(), person.Today, await person.LatestAsync(TestContext.Current.CancellationToken)));
        Assert.Equal((Day(own), Day(own)), (person.TodayFor(""), person.TodayFor("Nowhere/Known")));
        Assert.Equal(household.TodayIn(TimeZoneInfo.FindSystemTimeZoneById("Pacific/Honolulu")), person.TodayFor("Pacific/Honolulu"));
    }

    private static DateTimeOffset At(string moment) => DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture);

    private static DateOnly Day(string day) => DateOnly.Parse(day, CultureInfo.InvariantCulture);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SetZones(string home) : IZones
    {
        public TimeZoneInfo Home { get; set; } = TimeZoneInfo.FindSystemTimeZoneById(home);
        public TimeZoneInfo? Own { get; init; }
        public Task<TimeZoneInfo> OfAsync(ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Own ?? Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Own ?? Home);
    }
}
