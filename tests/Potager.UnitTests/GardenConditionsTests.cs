using Potager.Api;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.UnitTests;

/// <summary>What the advice goes by: the home's weather, when it's fresh, and what the home has chosen.</summary>
public class GardenConditionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 3, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 1);
    private static readonly PlantEntity Beans = new() { SowFrom = 9, SowTo = 1, Frost = (short)Frost.Tender, Start = (short)Start.Direct, MinSoilC = 16 };

    /// <summary>Frost from 20 May to 10 September, and a week of nights with the coldest <paramref name="on"/> days from now.</summary>
    private static HomeWeather Weather(double hoursOld = 1, double coldest = 9, int on = 3, double soil = 20) =>
        new("Mallee Hollow", Climate.WarmTemperate, -30.1, 150, Now.AddHours(-hoursOld), [.. Enumerable.Range(0, 100).Select(h => new WeatherHour(Now.AddHours(h), 15, null, null, null, null, null, null, null, null, null, soil, true, true))],
            [.. Enumerable.Range(0, 14).Select(d => new WeatherDay(Today.AddDays(d), d == on ? coldest : 9, 20, 0, 3, null, true, null, null, false))], [], new(2000, 5, 20), new(2000, 9, 10), "Someone", "", "");

    private static Conditions At(HomeWeather? weather, params (Setting Setting, object Value)[] chosen) => new GardenConditions(new(new Clock(), new Zones()), new NoWeather(), new Chosen(chosen)).Of(weather);

    [Fact]
    public void Fresh_weather_is_gone_by()
    {
        Assert.Equal((Advice.Wait, "Frost's likely on Sunday (about 1°)."), Said(At(Weather(coldest: 1))));
        Assert.Equal((Advice.Wait, "The soil's about 12°, and it wants 16°."), Said(At(Weather(soil: 12))));
        Assert.Equal((Advice.Now, ""), (Said(At(Weather())).Item1, At(Weather()).Says));
        // Last night's has been.
        Assert.Equal(Advice.Now, Said(At(Weather(coldest: -2, on: 0))).Item1);
    }

    [Fact]
    public void A_day_old_forecast_isnt_gone_by_and_it_says_so()
    {
        var old = At(Weather(hoursOld: 24, coldest: 1, soil: 12));
        Assert.Equal((Advice.Now, "No forecast: going by the usual dates."), (Said(old).Item1, old.Says));
        Assert.Equal("Nobody has said where home is, so this goes by the months alone.", At(null).Says);
        Assert.Equal(Advice.Now, Said(At(null)).Item1);
    }

    /// <summary>A source can give its days and not its hours: what was kept is judged by its own age.</summary>
    [Fact]
    public void Old_hours_arent_gone_by_when_only_the_days_are_new()
    {
        var weather = Weather(coldest: 1, soil: 12);
        Assert.Equal("Frost's likely on Sunday (about 1°).", Said(At(weather with { HoursAt = Now.AddHours(-24) })).Item2);
        Assert.Equal((Advice.Now, 0), (Said(At(Weather(soil: 12) with { HoursAt = Now.AddHours(-24) })).Item1, weather.Within(HomeWeather.Stale, Now.AddHours(6)).Hours.Count));
        Assert.Equal("The soil's about 12°, and it wants 16°.", Said(At(weather with { FetchedAt = Now.AddHours(-24) })).Item2);
        Assert.Equal(Now.AddHours(-24), (weather with { HoursAt = Now.AddHours(-24) }).Oldest);
    }

    [Fact, Setting("potager.frost_below")]
    public void A_garden_in_a_hollow_is_held_back_sooner()
    {
        Assert.Equal(Advice.Now, Said(At(Weather(coldest: 3))).Item1);
        Assert.Equal(Advice.Wait, Said(At(Weather(coldest: 3), (GardenSettings.FrostBelow, 4))).Item1);
    }

    [Fact, Setting("potager.frost_ahead")]
    public void How_far_ahead_frost_is_looked_for_is_the_homes()
    {
        Assert.Equal(Advice.Wait, Said(At(Weather(coldest: 1, on: 5))).Item1);
        Assert.Equal(Advice.Now, Said(At(Weather(coldest: 1, on: 5), (GardenSettings.FrostAhead, 4))).Item1);
    }

    [Fact, Setting("potager.sow_soon")]
    public void How_far_ahead_is_soon_is_the_homes()
    {
        PlantEntity corn = new() { SowFrom = 11, SowTo = 1 };
        Assert.Equal(Advice.Soon, At(Weather()).For(corn)!.Advice);
        Assert.Equal(Advice.Wait, At(Weather(), (GardenSettings.SowSoon, 30)).For(corn)!.Advice);
        Assert.Equal(Advice.Wait, At(Weather(), (GardenSettings.SowSoon, 30)).ByMonths(corn)!.Advice);
    }

    [Fact]
    public void Seed_is_still_wanted_for_what_frost_holds_back() => Assert.Equal(Advice.Now, At(Weather(coldest: 1)).ByMonths(Beans)!.Advice);

    [Fact]
    public void A_packets_own_days_count()
    {
        // 240 days from 1 October is past 20 May.
        Assert.Equal(Advice.Now, At(Weather()).For(Beans, 60)!.Advice);
        Assert.StartsWith("Too late this season: it needs 240 days", At(Weather()).For(Beans, 240)!.Why, StringComparison.Ordinal);
    }

    private static (Advice, string) Said(Conditions now) => now.For(Beans) is { } a ? (a.Advice, a.Why) : default;

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Zones : IZones
    {
        public TimeZoneInfo Home { get; } = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");
        public Task<TimeZoneInfo> OfAsync(System.Security.Claims.ClaimsPrincipal user, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<TimeZoneInfo> OfAsync(string subject, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private sealed class NoWeather : IWeather
    {
        public Task<HomeWeather?> GetAsync(DateOnly first, DateOnly last, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private sealed class Chosen((Setting Setting, object Value)[] chosen) : ISettings
    {
        public T Get<T>(Setting<T> setting, Whom whom = default) => chosen.Where(c => c.Setting.Id == setting.Id).Select(c => (T)c.Value).DefaultIfEmpty(setting.Of(setting.Usual)).First();
    }
}
