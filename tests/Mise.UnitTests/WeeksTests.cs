using Foyer.Host.Home;
using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>Half past three in the afternoon of the 21st, UTC. The zone is read each time, as the home may change it.</summary>
    [Theory]
    [InlineData(null, null, "2026-12-22")] // Brisbane's, as it was before anybody could choose
    [InlineData("Australia/Perth", null, "2026-12-21")]
    [InlineData("Nowhere/Land", null, "2026-12-22")]
    [InlineData(null, "Australia/Perth", "2026-12-21")]
    [InlineData("Australia/Perth", "Australia/Lindeman", "2026-12-22")]
    [InlineData("Australia/Perth", "Australia/Brisbane", "2026-12-22")]
    public async Task Today_is_where_home_is(string? files, string? chosen, string today)
    {
        await using var app = Foyer.Host.FoyerApp.Create(["--environment=Testing", "--Auth:Authority=http://localhost:1/foyer", "--ConnectionStrings:foyer=Host=unused", "--Logging:LogLevel:Default=None",
            .. files is null ? Array.Empty<string>() : ["--Home:TimeZone=" + files]], [new Mise.Server.MiseModule()]);
        var zones = app.Services.GetRequiredService<IZones>();
        var before = zones.Home.Id;
        app.Services.GetRequiredService<SettingsReader>().TakeUp(new(chosen is null ? [] : [new("home.time_zone", From.Household, null, "", new(chosen))], new Dictionary<string, Guid>()));
        Assert.Equal(files is "Australia/Perth" ? files : "Australia/Brisbane", before);
        Assert.Equal(chosen ?? before, zones.Home.Id);
        Assert.Equal(today, Weeks.ToText(Weeks.LocalDate(new DateTimeOffset(2026, 12, 21, 15, 30, 0, TimeSpan.Zero), zones)));
    }
}
