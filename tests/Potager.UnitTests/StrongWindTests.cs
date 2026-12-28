using Foyer;
using Potager.Rules;

namespace Potager.UnitTests;

public sealed class StrongWindTests
{
    // Ten in the morning at home.
    private static readonly DateTimeOffset Now = new(2026, 8, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Home = TimeZoneInfo.CreateCustomTimeZone("home", TimeSpan.FromHours(10), null, null);

    private static string Says(double hoursOld, params (int Ahead, double? Gust)[] hours) => Says(hoursOld, 60, 24, hours);

    private static string Says(double hoursOld, int strong, int ahead, params (int Ahead, double? Gust)[] hours) => StrongWind.Says(new("Mallee Hollow", default, -30.1, 150, Now.AddHours(-hoursOld),
        [.. hours.Select(h => new WeatherHour(Now.AddHours(h.Ahead), null, null, null, null, null, null, h.Gust, null, null, null, null, true, true))], [], [], null, null, "", "", ""), Now, Home, strong, ahead);

    [Fact]
    public void It_says_when_and_how_strong()
    {
        Assert.Equal("Strong wind this afternoon (gusts to 72 km/h): check ties and stakes.", Says(1, (1, 40), (4, 61), (5, 71.6), (6, 30)));
        Assert.StartsWith("Strong wind this evening", Says(1, (8, 60)), StringComparison.Ordinal);
        Assert.StartsWith("Strong wind overnight", Says(1, (16, 60)), StringComparison.Ordinal);
        Assert.StartsWith("Strong wind tomorrow morning", Says(1, (23, 60)), StringComparison.Ordinal);
    }

    [Fact]
    public void Its_quiet_when_there_isnt_any_or_nobody_knows()
    {
        Assert.Equal("", Says(1, (4, 59)));
        Assert.Equal("", Says(1, (4, null)));
        Assert.Equal("", Says(1, (25, 90), (0, 90)));
        Assert.Equal("", Says(6, (4, 90)));
        Assert.Equal("", StrongWind.Says(null, Now, Home, 60, 24));
    }

    [Fact, Setting("potager.wind_kmh"), Setting("potager.wind_ahead")]
    public void How_strong_and_how_far_ahead_are_the_homes()
    {
        Assert.Equal("", Says(1, 60, 24, (4, 50)));
        Assert.NotEqual("", Says(1, 50, 24, (4, 50)));
        Assert.Equal("", Says(1, 60, 24, (30, 70)));
        Assert.StartsWith("Strong wind tomorrow", Says(1, 60, 36, (30, 70)), StringComparison.Ordinal);
    }

    [Fact]
    public void Past_tomorrow_its_the_day_by_name()
    {
        var day = TimeZoneInfo.ConvertTime(Now, Home).AddDays(2).DayOfWeek;
        Assert.StartsWith($"Strong wind on {day} afternoon (", Says(1, 60, 72, (52, 70)), StringComparison.Ordinal);
        Assert.StartsWith($"Strong wind early on {day} (", Says(1, 60, 72, (39, 70)), StringComparison.Ordinal);
    }
}
