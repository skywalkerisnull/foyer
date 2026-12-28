using System.Net;
using System.Text;
using System.Text.Json;
using Foyer.Host.Data;
using Foyer.Host.Weather;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

/// <summary>ADR-0015: what a place is kept to, how days and climates are worked out, and what's asked of the weather service. The places and weather are invented.</summary>
public sealed class WeatherTests
{
    private static readonly TimeZoneInfo Sydney = TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney");
    private static readonly WeatherPlaceEntity Place = new() { Town = "Somewhere", LatitudeTenths = -301, LongitudeTenths = 1500, ElevationM = 400 };

    [Theory]
    [InlineData(-30.0512345, -301, "-30.1")]
    [InlineData(-30.0499999, -300, "-30.0")]
    [InlineData(150.95, 1510, "151.0")]
    [InlineData(-0.04, 0, "0.0")]
    public void A_place_is_kept_to_a_tenth_of_a_degree_however_its_typed(double typed, short kept, string sent) => Assert.Equal((kept, sent), (WeatherRules.Tenths(typed), WeatherRules.Degrees(kept)));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(24, 0)]
    [InlineData(25, 50)]
    [InlineData(612, 600)]
    [InlineData(5000, 5000)]
    public void A_height_is_kept_to_fifty_metres(int typed, short kept) => Assert.Equal(kept, WeatherRules.Height(typed));

    [Fact]
    public void What_the_page_says_is_sent_is_what_is_sent()
    {
        Assert.Equal("−30.1, 150.0 and 400 m", WeatherRules.Sent(Place));
        Assert.Equal("−30.1, 150.0", WeatherRules.Sent(new() { Town = "x", LatitudeTenths = -301, LongitudeTenths = 1500 }));
    }

    [Fact]
    public void Days_are_added_up_by_the_homes_clock()
    {
        // Clocks go forward there at 2 am on 4 October 2026: a day of 23 hours.
        var begins = WeatherRules.Begins(new(2026, 10, 3), Sydney);
        Assert.Equal(new DateTimeOffset(2026, 10, 2, 14, 0, 0, TimeSpan.Zero), begins);
        var hours = Enumerable.Range(0, 72).Select(h => new WeatherHourEntity { At = begins.AddHours(h), TemperatureC = h, RainMm = 1, GustKmh = h, Et0Mm = h == 30 ? null : 0.1m, Forecast = h >= 30 }).ToList();
        var days = WeatherRules.Days(hours, Sydney);
        Assert.Equal([(new DateOnly(2026, 10, 3), 24, false), (new(2026, 10, 4), 23, true), (new(2026, 10, 5), 24, true), (new(2026, 10, 6), 1, true)], days.Select(d => (d.Day, (int)d.Hours, d.Forecast)));
        // Midnight's rain and gust are of the hour before it, so they're the day's that's ending; its temperature is the new day's.
        Assert.Equal((0m, 23m, 24m, 24m), (days[0].MinC, days[0].MaxC, days[0].RainMm, days[0].GustKmh));
        Assert.Equal((24m, 46m, 23m, 47m), (days[1].MinC, days[1].MaxC, days[1].RainMm, days[1].GustKmh));
        Assert.Equal(2.2m, days[1].Et0Mm);
        Assert.Null(WeatherRules.Days([new() { At = begins }], Sydney)[0].RainMm);
    }

    /// <summary>Against the US Naval Observatory's times (https://aa.usno.navy.mil/api/rstt/oneday, read 28 December 2026), in UTC.</summary>
    [Theory]
    [InlineData("2026-06-21", -33.9, 151.2, "21:00", "06:54")]
    [InlineData("2026-12-21", 51.5, 0.0, "08:03", "15:53")]
    [InlineData("2026-10-15", -42.9, 147.3, "19:19", "08:33")]
    public void Sunrise_and_sunset_are_within_two_minutes_of_the_almanac(string day, double latitude, double longitude, string rises, string sets)
    {
        // The almanac's day is UTC's: in the east, the sunrise in it belongs to the next day there.
        var date = DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture);
        var near = new[] { date, date.AddDays(1) }.Select(d => Sun.On(d, latitude, longitude)!.Value).ToList();
        Assert.InRange(Apart(near.Select(n => n.Rises), rises), 0, 2);
        Assert.InRange(Apart(near.Select(n => n.Sets), sets), 0, 2);
        double Apart(IEnumerable<DateTimeOffset> ours, string almanac) => ours.Min(at => Math.Abs((at - new DateTimeOffset(date, TimeOnly.Parse(almanac, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero)).TotalMinutes));
    }

    [Fact]
    public void The_sun_neither_rises_nor_sets_at_the_poles() => Assert.Null(Sun.On(new(2026, 12, 21), -80, 0));

    [Theory]
    [InlineData(2.0, false)]
    [InlineData(1.9, true)]
    [InlineData(-3.0, true)]
    [InlineData(null, false)]
    public void A_frosty_night_is_below_two_degrees_as_the_bureau_counts(double? min, bool frosty) => Assert.Equal(frosty, ClimateRules.IsFrosty((decimal?)min));

    private static List<PastDay> Years(int from, int to, Func<DateOnly, decimal> min, decimal rain = 2)
    {
        var first = new DateOnly(from, 1, 1);
        return [.. Enumerable.Range(0, new DateOnly(to, 12, 31).DayNumber - first.DayNumber + 1).Select(first.AddDays).Select(d => new PastDay(d, min(d), 25, rain, 4))];
    }

    [Fact]
    public void The_usual_frost_is_the_middle_year_of_ten()
    {
        // First frosts from 1 to 10 June and last ones from 1 to 10 August; a cold night in January is no season's first.
        var days = Years(2016, 2025, d => (d.Month, d.Day) == (6, d.Year - 2015) || (d.Month, d.Day) == (8, d.Year - 2015) || (d.Month, d.Day) == (1, 5) ? 1 : 10);
        var usual = ClimateRules.Usual(days, south: true);
        Assert.Equal((new DateOnly(2000, 6, 5), new DateOnly(2000, 8, 5)), (usual.FirstFrost, usual.LastFrost));
        Assert.Equal((12, 1m, 1m, 0m), (usual.Months.Count, usual.Months[0].FrostNights, usual.Months[5].FrostNights, usual.Months[6].FrostNights));
        Assert.Equal((62m, 4m, 25m), (usual.Months[0].MeanRainMm, usual.Months[0].MeanEt0Mm, usual.Months[0].MeanMaxC));
    }

    [Fact]
    public void In_the_north_a_season_runs_over_the_new_year()
    {
        var days = Years(2016, 2025, d => (d.Month, d.Day) is (11, 10) or (3, 20) ? 0 : 10);
        Assert.Equal((new DateOnly(2000, 11, 10), new DateOnly(2000, 3, 20)), ClimateRules.Frosts(days, south: false));
    }

    [Fact]
    public void Fewer_than_three_frosty_years_is_no_usual_frost()
    {
        Assert.Equal((null, null), ClimateRules.Frosts(Years(2016, 2025, d => d.Year < 2018 && d is { Month: 7, Day: 1 } ? 0 : 10), south: true));
        Assert.NotNull(ClimateRules.Frosts(Years(2016, 2025, d => d.Year < 2019 && d is { Month: 7, Day: 1 } ? 0 : 10), south: true).First);
        Assert.Equal((null, null), ClimateRules.Frosts([], south: true));
    }

    /// <summary>"Hardly ever a frosty night" and "Usual frost: 1 July to 1 July" are never both said.</summary>
    [Fact]
    public void Where_its_hardly_ever_frosty_there_is_no_usual_frost()
    {
        var seldom = ClimateRules.Usual(Years(2016, 2025, d => d.Year < 2021 && d is { Month: 7, Day: 1 } ? 0 : 10), south: true);
        Assert.Equal(("Hardly ever a frosty night.", null, null), (ClimateRules.Suggest(seldom.Months).Why, seldom.FirstFrost, seldom.LastFrost));
        var yearly = ClimateRules.Usual(Years(2016, 2025, d => d is { Month: 7, Day: 1 } ? 0 : 10), south: true);
        Assert.Equal(("About 1 frosty night a year.", new DateOnly(2000, 7, 1)), (ClimateRules.Suggest(yearly.Months).Why, yearly.FirstFrost));
    }

    [Theory]
    [InlineData(20, 100, 0, Climate.Arid, "About 240 mm of rain a year.")]
    [InlineData(100, 16, 0, Climate.Tropical, "Nights in its coldest month are about 16°.")]
    [InlineData(100, 10, 0, Climate.Subtropical, "Hardly ever a frosty night.")]
    [InlineData(100, 8, 2, Climate.Subtropical, "About 2 frosty nights a year.")]
    [InlineData(100, 6, 3, Climate.WarmTemperate, "About 3 frosty nights a year.")]
    [InlineData(100, 6, 30, Climate.WarmTemperate, "About 30 frosty nights a year.")]
    [InlineData(100, 2, 31, Climate.CoolTemperate, "About 31 frosty nights a year.")]
    public void The_climate_suggested_follows_frost_and_rain(int rainAMonth, int coldest, int frosts, Climate climate, string why) =>
        Assert.Equal((climate, why), ClimateRules.Suggest([.. Enumerable.Range(1, 12).Select(m => new ClimateMonthEntity { Month = (short)m, MeanRainMm = rainAMonth, MeanMinC = m == 7 ? coldest : coldest + 5, FrostNights = m == 7 ? frosts : 0 })]));

    [Fact]
    public void Nothing_is_suggested_of_a_place_nobody_has_looked_at() => Assert.Equal((Climate.Unknown, ""), ClimateRules.Suggest([]));

    [Fact]
    public void A_town_is_found_by_how_it_starts_the_biggest_first_and_already_rounded()
    {
        var found = Towns.Starting("new").ToList();
        Assert.Equal(Towns.Most, found.Count);
        Assert.All(found, t => Assert.StartsWith("New", t.Name, StringComparison.Ordinal));
        Assert.Equal(found[0], Towns.Find(found[0].Id));
        Assert.Null(Towns.Find("no such place"));
        Assert.All(Towns.Starting(""), t => Assert.Equal(0, t.ElevationM % 50));
    }

    [Theory]
    [InlineData(null, "No weather yet")]
    [InlineData(1, "Weather from just now")]
    [InlineData(40, "Weather from 40 minutes ago")]
    [InlineData(100, "Weather from an hour ago")]
    [InlineData(1439, "Weather from 23 hours ago")]
    [InlineData(1440, "No weather since Sunday")]
    [InlineData(14400, "No weather since 18 December")]
    public void How_old_it_is_is_said_the_same_way_everywhere(int? minutes, string said)
    {
        var now = new DateTimeOffset(2026, 12, 28, 2, 0, 0, TimeSpan.Zero);
        Assert.Equal(said, HomeWeather.Age(minutes is { } m ? now.AddMinutes(-m) : null, now, Sydney));
    }

    [Fact]
    public async Task An_answer_is_read_whole_and_an_hour_to_come_is_a_forecast()
    {
        var now = new DateTimeOffset(2026, 12, 28, 2, 30, 0, TimeSpan.Zero);
        var service = new Service(Answer(now));
        var hours = await service.Ask().ForecastAsync(Place, now, TestContext.Current.CancellationToken);
        Assert.Equal(15 * 24, hours.Count);
        Assert.Equal((21.3m, (short)55, (short)180), (hours[0].TemperatureC, hours[0].HumidityPct, hours[0].WindFromDeg));
        Assert.Null(hours[1].TemperatureC);
        Assert.Equal((7 * 24) + 3, hours.Count(h => !h.Forecast));
        // The seventh day from today is whole in Brisbane, where it's half past twelve, and at eight that morning, when UTC was still on yesterday.
        Assert.True(hours[^1].At >= now.AddDays(7));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"hourly":{"time":[]}}""")]
    [InlineData("short")]
    [InlineData("mad")]
    [InlineData("empty")]
    [InlineData("old")]
    [InlineData("early")]
    [InlineData("gap")]
    [InlineData("behind")]
    public async Task Half_an_answer_is_no_answer(string answer)
    {
        var now = new DateTimeOffset(2026, 12, 28, 2, 30, 0, TimeSpan.Zero);
        var text = answer switch { "short" => Answer(now, dewPoints: Hours - 1), "mad" => Answer(now, temperature: 900), "empty" => Answer(now, temperature: null), "old" => Answer(now.AddDays(-20)), "early" => Answer(now.AddDays(3)), "gap" => Answer(now, step: 2), "behind" => Answer(now, until: 7 * 24), _ => answer };
        await Assert.ThrowsAsync<NoWeatherException>(() => new Service(text).Ask().ForecastAsync(Place, now, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Past_days_are_the_ones_asked_for(bool wrong)
    {
        DateOnly from = new(2025, 1, 1), to = new(2025, 1, 31);
        var days = Enumerable.Range(0, 31).Select(from.AddDays).ToList();
        if (wrong) days[5] = days[4];
        object All(double figure) => days.Select(_ => figure);
        var service = new Service(JsonSerializer.Serialize(new { daily = new { time = days.Select(d => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), temperature_2m_min = All(9), temperature_2m_max = All(20), precipitation_sum = All(1), et0_fao_evapotranspiration = All(4) } }));
        var asked = service.Ask().PastAsync(Place, from, to, TestContext.Current.CancellationToken);
        if (wrong) await Assert.ThrowsAsync<NoWeatherException>(() => asked);
        else Assert.Equal(31, (await asked).Count);
    }

    [Fact]
    public async Task Only_a_rough_place_goes_out_and_never_the_homes_time_zone()
    {
        var service = new Service("{}");
        await Assert.ThrowsAsync<NoWeatherException>(() => service.Ask().ForecastAsync(Place, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NoWeatherException>(() => service.Ask().PastAsync(Place, new(2016, 1, 1), new(2025, 12, 31), TestContext.Current.CancellationToken));
        Assert.Equal(
        [
            "https://api.open-meteo.com/v1/forecast?latitude=-30.1&longitude=150.0&elevation=400&hourly=temperature_2m,relative_humidity_2m,dew_point_2m,precipitation,precipitation_probability,wind_speed_10m,wind_gusts_10m,wind_direction_10m,cloud_cover,et0_fao_evapotranspiration,soil_temperature_6cm&past_days=7&forecast_days=8&wind_speed_unit=kmh&timeformat=unixtime",
            "https://archive-api.open-meteo.com/v1/archive?latitude=-30.1&longitude=150.0&elevation=400&start_date=2016-01-01&end_date=2025-12-31&daily=temperature_2m_min,temperature_2m_max,precipitation_sum,et0_fao_evapotranspiration&timezone=auto",
        ], service.Asked);
    }

    [Fact]
    public async Task A_service_the_household_runs_itself_is_asked_for_both()
    {
        var service = new Service("{}");
        await Assert.ThrowsAsync<NoWeatherException>(() => service.Ask("http://weather.example:8080/").ForecastAsync(Place, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NoWeatherException>(() => service.Ask("http://weather.example:8080/").PastAsync(Place, new(2016, 1, 1), new(2025, 12, 31), TestContext.Current.CancellationToken));
        Assert.All(service.Asked, a => Assert.StartsWith("http://weather.example:8080/v1/", a, StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_is_added_to_a_request_on_its_way_out()
    {
        using var handler = OpenMeteo.CreateHandler(new ConfigurationBuilder().Build());
        Assert.Equal((false, false, null), (handler.UseCookies, handler.AllowAutoRedirect, handler.ActivityHeadersPropagator));
        // The one that refuses addresses inside the house.
        Assert.NotNull(handler.ConnectCallback);
    }

    private const int Hours = 15 * 24;

    private static string Answer(DateTimeOffset now, double? temperature = 21.26, int dewPoints = Hours, int step = 1, int until = Hours)
    {
        var first = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-7);
        var each = Enumerable.Range(0, Hours).ToList();
        object All(double figure) => each.Select(_ => figure);
        return JsonSerializer.Serialize(new
        {
            hourly = new Dictionary<string, object>
            {
                ["time"] = each.Select(h => first.AddHours(h * step).ToUnixTimeSeconds()), ["temperature_2m"] = each.Select(h => h == 1 || h >= until ? null : temperature), ["relative_humidity_2m"] = All(55), ["dew_point_2m"] = Enumerable.Repeat(12.0, dewPoints),
                ["precipitation"] = All(0), ["precipitation_probability"] = All(10), ["wind_speed_10m"] = All(12), ["wind_gusts_10m"] = All(20), ["wind_direction_10m"] = All(180), ["cloud_cover"] = All(0),
                ["et0_fao_evapotranspiration"] = All(0.1), ["soil_temperature_6cm"] = All(18),
            },
        });
    }

    private sealed class Service(string answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Asked { get; } = [];
        public OpenMeteo Ask(string? own = null) => new(this, new ConfigurationBuilder().AddInMemoryCollection([new("Weather:BaseUrl", own)]).Build());
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal([$"User-Agent: {OpenMeteo.Agent}"], request.Headers.Select(h => $"{h.Key}: {string.Join(' ', h.Value)}"));
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") });
        }
    }
}
