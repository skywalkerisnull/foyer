using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;
using Foyer.Host.Weather;

namespace Foyer.UnitTests;

/// <summary>ADR-0015: weather from the household's own Home Assistant. What it lacks is null and never nought, whatever its units. The weather is invented.</summary>
public sealed class HouseWeatherTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 28, 2, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    private static JsonElement Json(object of) => JsonSerializer.SerializeToElement(of);
    private static Dictionary<string, object> Entry(int hour, params (string Name, object Value)[] figures) => new(figures.Select(f => KeyValuePair.Create(f.Name, f.Value))) { ["datetime"] = Noon.AddHours(hour).ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
    private static readonly JsonElement Metric = Json(new { temperature_unit = "°C", wind_speed_unit = "km/h", precipitation_unit = "mm" });

    [Fact]
    public void Foyer_asks_home_assistant_for_a_forecast_and_no_other_service()
    {
        Assert.True(HomeAssistantLink.MaySend(HttpMethod.Post, "api/services/weather/get_forecasts?return_response"));
        Assert.True(HomeAssistantLink.MaySend(HttpMethod.Post, "api/events/foyer_timer_done"));
        Assert.True(HomeAssistantLink.MaySend(HttpMethod.Get, "api/states/sensor.garden"));
        foreach (var path in new[]
        {
            "api/services/light/turn_on", "api/services/switch/turn_off", "api/services/weather/get_forecast", "api/services/weather/get_forecasts", "api/services/homeassistant/restart", "api/services/weather/get_forecasts?return_response&x",
            "api/states/light.kitchen", "api/events/homeassistant_stop", "api/events/foyer_a/../../services/light/turn_on", "api/events/foyer_timer_done\n", "api/template", "api/config/core/check_config", "api/intent/handle",
        }) Assert.False(HomeAssistantLink.MaySend(HttpMethod.Post, path), path);
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch }) Assert.False(HomeAssistantLink.MaySend(method, "api/states/light.kitchen"));
    }

    [Theory]
    [InlineData("km/h", 36, 36)]
    [InlineData("m/s", 10, 36)]
    [InlineData("mph", 10, 16.09344)]
    [InlineData("kn", 10, 18.52)]
    [InlineData("ft/s", 10, 10.9728)]
    public void Wind_comes_in_any_unit_that_is_one(string unit, double said, double kept) => Assert.Equal(kept, (double)HouseRules.KilometresAnHour(unit)!((decimal)said), 0.0001);

    [Fact]
    public void A_unit_that_isnt_known_is_refused()
    {
        Assert.Null(HouseRules.KilometresAnHour("Beaufort"));
        Assert.Null(HouseRules.Millimetres("mm/h"));
        Assert.Null(HouseRules.Celsius("degrees"));
        Assert.Null(HouseRules.Celsius(null));
        Assert.Equal((25m, 25.4m, 20m), (HouseRules.Celsius("°F")!(77), HouseRules.Millimetres("in")!(1), HouseRules.Celsius("K")!(293.15m)));
        // The rest of what that weather says is still good.
        var hour = HouseRules.Hours(Json(new[] { Entry(0, ("temperature", 20.0), ("wind_speed", 4.0)) }), Json(new { temperature_unit = "°C", wind_speed_unit = "Beaufort" }), Noon)[0];
        Assert.Equal((20m, null), (hour.TemperatureC, hour.WindKmh));
    }

    [Fact]
    public void What_a_forecast_leaves_out_is_unknown_and_not_nought()
    {
        var hour = Assert.Single(HouseRules.Hours(Json(new[] { Entry(1, ("condition", "sunny"), ("temperature", 20.04)) }), Metric, Noon));
        Assert.Equal((20.0m, true), (hour.TemperatureC, hour.Forecast));
        Assert.Equal((null, null, null, null, null, null, null), (hour.HumidityPct, hour.RainMm, hour.RainChancePct, hour.WindKmh, hour.GustKmh, hour.WindFromDeg, hour.CloudPct));
        Assert.Null(hour.Et0Mm);
        // Not a number, or not one that can be.
        var odd = Assert.Single(HouseRules.Hours(Json(new[] { Entry(1, ("temperature", 20), ("humidity", "55"), ("wind_speed", -3), ("precipitation", 9999)) }), Metric, Noon));
        Assert.Equal((null, null, null), (odd.HumidityPct, odd.WindKmh, odd.RainMm));
        Assert.Empty(HouseRules.Hours(default, Metric, Noon));
        Assert.Empty(HouseRules.Hours(Json(new[] { "rain" }), Metric, Noon));
    }

    [Fact]
    public void Rain_to_come_in_an_hour_is_kept_with_the_hour_that_ends_it()
    {
        var hours = HouseRules.Hours(Json(new[] { Entry(1, ("temperature", 20), ("precipitation", 1.5), ("precipitation_probability", 70), ("wind_gust_speed", 40), ("wind_bearing", "SW")), Entry(2, ("temperature", 21), ("precipitation", 0)) }), Metric, Noon);
        Assert.Equal([1, 2, 3], hours.Select(h => (int)(h.At - Noon).TotalHours));
        Assert.Equal((null, (short)225), (hours[0].RainMm, hours[0].WindFromDeg));
        Assert.Equal((1.5m, (short)70, 40m, 21m), (hours[1].RainMm, hours[1].RainChancePct, hours[1].GustKmh, hours[1].TemperatureC));
        Assert.Equal((0m, null), (hours[2].RainMm, hours[2].TemperatureC));
    }

    [Fact]
    public void Three_hours_rain_isnt_an_hours()
    {
        var hours = HouseRules.Hours(Json(new[] { Entry(0, ("temperature", 20)), Entry(1, ("temperature", 21)), Entry(4, ("temperature", 25), ("precipitation", 6)) }), Metric, Noon);
        Assert.Equal([20m, 21m], hours.Select(h => h.TemperatureC));
    }

    private static List<Reading> Said(params (double Hours, decimal? Value)[] of) => [.. of.Select(r => new Reading(Noon.AddHours(r.Hours), r.Value))];

    [Fact]
    public void A_gauge_that_starts_again_at_midnight_is_still_added_up()
    {
        var gauge = Said((-3, 10), (0.5, 12), (1.5, 0), (1.7, 3), (3.2, 2.9m), (4.5, null), (6.5, 4));
        Assert.Equal([2m, 3m, 0m, 0m], [HouseRules.Rise(gauge, Noon.AddHours(1)), HouseRules.Rise(gauge, Noon.AddHours(2)), HouseRules.Rise(gauge, Noon.AddHours(3)), HouseRules.Rise(gauge, Noon.AddHours(4))]);
        // Away for all of an hour: what fell then is counted when it's back, so the hour itself is nought and not the forecast's to fill as well.
        Assert.Equal(0m, HouseRules.Rise(gauge, Noon.AddHours(6)));
        Assert.Equal(1.1m, HouseRules.Rise(gauge, Noon.AddHours(7)));
        Assert.Null(HouseRules.Rise([], Noon));
        // Not back yet, or never there before: nobody knows.
        Assert.Null(HouseRules.Rise(Said((-3, 10), (0, null)), Noon.AddHours(2)));
        Assert.Null(HouseRules.Rise(Said((-3, null), (0.5, 4)), Noon));
        Assert.Null(HouseRules.Rise(Said((-3, null), (0.5, 4)), Noon.AddHours(1)));
    }

    [Fact]
    public void A_sensor_gone_quiet_isnt_taken_at_its_last_word()
    {
        var gauge = Said((-20, 10), (-5, 12));
        // Lately heard from, though it says the same.
        Assert.Equal(0m, HouseRules.Rise(HouseRules.Heard(gauge, Noon.AddHours(-1), Noon), Noon));
        // Nothing for five hours: what it measured until then stands, and no rain since isn't assumed.
        var quiet = HouseRules.Heard(gauge, Noon.AddHours(-5), Noon);
        Assert.Equal((0m, 2m), (HouseRules.Rise(quiet, Noon.AddHours(-6)), HouseRules.Rise(quiet, Noon.AddHours(-5))));
        Assert.Null(HouseRules.Rise(quiet, Noon.AddHours(-4)));
        Assert.Null(HouseRules.AsOf(quiet, Noon));
        // Quiet since before its history begins, which starts with what it was then.
        Assert.All(HouseRules.Heard(Said((-24, 10)), Noon.AddDays(-3), Noon), r => Assert.Null(r.Value));
    }

    [Fact]
    public void When_a_sensor_last_reported_is_read_on_older_versions_too()
    {
        Assert.Equal(Noon, HouseRules.Reported(Json(new { last_changed = Noon.AddDays(-2), last_updated = Noon.AddDays(-1), last_reported = Noon })));
        Assert.Equal(Noon, HouseRules.Reported(Json(new { last_changed = Noon.AddDays(-2), last_updated = Noon })));
        Assert.Null(HouseRules.Reported(Json(new { state = "3" })));
    }

    [Fact]
    public void A_forecast_that_isnt_for_now_is_refused()
    {
        List<WeatherHourEntity> From(int first, int last) => [.. Enumerable.Range(first, last - first + 1).Select(h => new WeatherHourEntity { At = Noon.AddHours(h), TemperatureC = 20 })];
        List<WeatherDayEntity> Days(int first) => [.. Enumerable.Range(first, 3).Select(d => new WeatherDayEntity { Day = new DateOnly(2026, 12, 28).AddDays(d), MaxC = 30 })];
        var today = new DateOnly(2026, 12, 28);
        Assert.True(HouseRules.ForNow(From(0, 48), Days(0), Noon.AddMinutes(20), today));
        // Many start with the next hour, or in the evening with tomorrow.
        Assert.True(HouseRules.ForNow(From(1, 48), Days(1), Noon, today));
        Assert.True(HouseRules.ForNow([], Days(0), Noon, today));
        Assert.False(HouseRules.ForNow(From(-48, 0), Days(0), Noon.AddMinutes(20), today));
        Assert.False(HouseRules.ForNow(From(30, 48), Days(0), Noon, today));
        Assert.False(HouseRules.ForNow([], Days(-3), Noon, today));
        Assert.False(HouseRules.ForNow([], Days(2), Noon, today));
    }

    [Fact]
    public void Wind_is_averaged_and_a_gust_is_the_strongest()
    {
        var wind = Said((-1, 10), (0.25, 20), (0.75, 40), (1, null));
        Assert.Equal(22.5m, HouseRules.Mean(wind, Noon.AddHours(1)));
        Assert.Equal(40m, HouseRules.Most(wind, Noon.AddHours(1)));
        Assert.Null(HouseRules.Mean(wind, Noon.AddHours(2)));
        Assert.Null(HouseRules.Most(wind, Noon.AddHours(2)));
        Assert.Equal((10m, 40m, null), (HouseRules.AsOf(wind, Noon), HouseRules.AsOf(wind, Noon.AddMinutes(59)), HouseRules.AsOf(wind, Noon.AddHours(1))));
    }

    [Fact]
    public void A_sensors_history_is_read_with_its_gaps()
    {
        var history = Json(new[] { new object[] { new { state = "3.5", last_changed = Noon.AddHours(1) }, new { state = "unavailable", last_changed = Noon.AddHours(2) }, new { state = "2", last_changed = Noon } } });
        Assert.Equal(Said((0, 2), (1, 3.5m), (2, null)), HouseRules.Readings(history, v => v));
        Assert.Empty(HouseRules.Readings(Json("odd"), v => v));
    }

    [Fact]
    public void What_was_measured_at_home_comes_before_what_was_forecast_figure_by_figure()
    {
        var merged = Assert.Single(HouseRules.Merge([new() { At = Noon, RainMm = 4 }], [new() { At = Noon, RainMm = 0, TemperatureC = 21 }], [new() { At = Noon, TemperatureC = 25, Et0Mm = 0.3m }]));
        Assert.Equal((4m, 21m, 0.3m), (merged.RainMm, merged.TemperatureC, merged.Et0Mm));
        // The forecast's wind stays beside the sensor's: spraying goes by whichever is stricter.
        var wind = Assert.Single(HouseRules.Merge([new() { At = Noon, WindKmh = 6 }], [new() { At = Noon, WindKmh = 18, ForecastWindKmh = 18 }]));
        Assert.Equal((6m, 18m), (wind.WindKmh, wind.ForecastWindKmh));
    }

    /// <summary>FAO Irrigation and Drainage Paper 56, example 8: 13.1 mm a day at 20 degrees south on 3 September, read 28 December 2026.</summary>
    [Fact]
    public void The_suns_strength_above_the_air_is_as_the_fao_works_it_out() => Assert.Equal(13.1, Evaporation.AboveTheAir(new(2025, 9, 3), -20), 0.05);

    [Fact]
    public void A_days_drying_is_worked_out_roughly_from_its_temperatures()
    {
        // 0.0023 x (20 + 17.8) x the square root of 16 x 13.1.
        Assert.InRange(Evaporation.Rough(new(2025, 9, 3), -20, 12, 28)!.Value, 4.53m, 4.59m);
        Assert.Null(Evaporation.Rough(new(2025, 9, 3), -20, null, 28));
        Assert.Null(Evaporation.Rough(new(2025, 9, 3), -20, 29, 28));
        Assert.True(Evaporation.Rough(new(2025, 6, 21), -80, -30, -20) >= 0);
    }

    [Fact]
    public void Days_past_the_hours_are_as_the_forecast_gives_them_and_say_so()
    {
        var first = new DateOnly(2026, 12, 28);
        var given = HouseRules.Days(Json(new[] { Entry(-12, ("temperature", 30), ("templow", 14)), Entry(12, ("temperature", 32), ("templow", 16), ("precipitation", 5)), Entry(36, ("temperature", 33)) }), Metric, Brisbane);
        Assert.Equal([first, first.AddDays(1), first.AddDays(2)], given.Select(d => d.Day));
        WeatherDayEntity[] added = [new() { Day = first, Hours = 24, MinC = 15, MaxC = 29, Et0Mm = 6.1m, Forecast = true }, new() { Day = first.AddDays(1), Hours = 5, MinC = 20, MaxC = 21 }];
        var kept = WeatherRules.Complete(added, given, [], -27.5);
        // Whole hours, then the day as forecast, never the coldest of five hours.
        Assert.Equal((15m, 29m, 6.1m, false), (kept[0].MinC, kept[0].MaxC, kept[0].Et0Mm, kept[0].Et0Rough));
        Assert.Equal((16m, 32m, 5m, true), (kept[1].MinC, kept[1].MaxC, kept[1].RainMm, kept[1].Et0Rough));
        // Without a low there's nothing to work it out from.
        Assert.Equal((33m, null, null, false), (kept[2].MaxC, kept[2].MinC, kept[2].Et0Mm, kept[2].Et0Rough));
        // Hours kept from an earlier forecast don't go before the days that have just come.
        Assert.Equal(32m, WeatherRules.Complete([added[0], new() { Day = first.AddDays(1), Hours = 24, MinC = 10, MaxC = 21 }], given, [], -27.5, after: first)[1].MaxC);
        // The evening's forecast may no longer have today in it.
        Assert.Equal(29m, Assert.Single(WeatherRules.Complete([new() { Day = first, Hours = 9, MaxC = 21 }], [], [added[0]], -27.5)).MaxC);
    }

    [Fact]
    public void Part_of_a_days_rain_isnt_its_rain()
    {
        var begins = WeatherRules.Begins(new(2026, 12, 28), Brisbane);
        List<WeatherHourEntity> Day(int known) => [.. Enumerable.Range(0, 25).Select(h => new WeatherHourEntity { At = begins.AddHours(h), RainMm = h <= known ? 1 : null })];
        Assert.Equal(23m, WeatherRules.Days(Day(23), Brisbane)[0].RainMm);
        Assert.Null(WeatherRules.Days(Day(12), Brisbane)[0].RainMm);
    }
}
