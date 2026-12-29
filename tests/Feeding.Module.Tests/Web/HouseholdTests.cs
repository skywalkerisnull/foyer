using Feeding.Module.Web;
using Foyer;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module.Tests.Web;

/// <summary>A new record's time, in the hour the clocks repeat: in Sydney 02:00 to 03:00 on 5 April 2026, from 15:00Z and again from 16:00Z.</summary>
public class HouseholdTests
{
    [Theory]
    [InlineData("2026-04-04T16:30:20Z", "02:30", "2026-04-04T16:30Z")] // The second time round, just now.
    [InlineData("2026-04-04T15:30:20Z", "02:30", "2026-04-04T15:30Z")] // The first: the second hasn't been.
    [InlineData("2026-04-04T16:05:00Z", "02:59", "2026-04-04T15:59Z")]
    [InlineData("2026-04-04T16:30:20Z", "01:30", "2026-04-04T14:30Z")]
    public void A_time_that_came_twice_is_the_last_one_that_has_been(string now, string typed, string expected)
    {
        var home = new Household(new InSydney(), new Ways(new Chosen(), new HttpContextAccessor()), new At(DateTimeOffset.Parse(now)));
        var errors = new Dictionary<string, string>();
        var read = home.Instant(new(new Dictionary<string, string> { ["date"] = "2026-04-05", ["time"] = typed }), "date", "time", errors);
        Assert.Empty(errors);
        Assert.Equal(DateTimeOffset.Parse(expected), read!.ToDateTimeOffset());
    }

    private sealed class InSydney : IZones
    {
        public TimeZoneInfo Home => TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => Task.FromResult(Home);
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => Task.FromResult(Home);
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
