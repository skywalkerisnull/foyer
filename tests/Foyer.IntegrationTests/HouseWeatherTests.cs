using Foyer.Tests;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Weather;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0015: with the household's own Home Assistant chosen nothing leaves the house, and what's wrong with it is said. The Home Assistant and its weather are invented.</summary>
public sealed class HouseWeatherTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Forecasts = "/api/services/weather/get_forecasts";

    private static async Task<JsonElement> PutAsync(HttpClient api, string path, object body)
    {
        using var answer = await api.PutAsJsonAsync(path, body, Ct);
        var said = await answer.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(answer.IsSuccessStatusCode, said.ToString());
        return said;
    }

    private static Task<JsonElement> ReadAsync(HttpClient api, string path = "/v1/weather") => api.GetFromJsonAsync<JsonElement>(path, Ct);
    private static WeatherWorker Worker(Arrangement foyer) => foyer.Of("foyer").Services.GetRequiredService<WeatherWorker>();

    private static async Task DoAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Has it fetched again. The server's own worker may get to it first, which is as good.</summary>
    private static async Task FetchAsync(Arrangement foyer, string until = "last_ok_at IS NOT NULL")
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var there = data.CreateCommand($"SELECT count(*) FROM home.weather_place WHERE {until}");
        await Worker(foyer).RoundAsync(Ct);
        for (var i = 0; i < 100 && (long)(await there.ExecuteScalarAsync(Ct))! == 0; i++) await Task.Delay(100, Ct);
        Assert.Equal(1L, await there.ExecuteScalarAsync(Ct));
    }

    /// <summary>A house with a forecast that has no gusts, as many haven't, a rain gauge, and a light nobody asked about.</summary>
    private static void Furnish(Arrangement foyer)
    {
        var (says, now) = (foyer.Outside.HouseSays, HouseRules.Hour(DateTimeOffset.UtcNow));
        var weather = new { entity_id = "weather.home", state = "sunny", last_changed = now, attributes = new { friendly_name = "Our forecast", temperature_unit = "°C", wind_speed_unit = "m/s", precipitation_unit = "mm", supported_features = 3, attribution = "Weather by Someone" } };
        var gauge = new { entity_id = "sensor.gauge", state = "7", last_changed = now, attributes = new { friendly_name = "Rain gauge", device_class = "precipitation", state_class = "total_increasing", unit_of_measurement = "mm" } };
        var odd = new { entity_id = "sensor.old_vane", state = "3", last_changed = now, attributes = new { friendly_name = "Old vane", device_class = "wind_speed", unit_of_measurement = "Beaufort" } };
        says["/api/config"] = """{"location_name":"Our place","version":"2026.12.1","latitude":-30.05123,"longitude":150.04444,"elevation":412}""";
        says["/api/states"] = JsonSerializer.Serialize(new object[] { weather, gauge, odd, new { entity_id = "light.kitchen", state = "on", attributes = new { } } });
        says["/api/states/weather.home"] = JsonSerializer.Serialize(weather);
        says["/api/states/sensor.gauge"] = JsonSerializer.Serialize(gauge);
        says["/api/history sensor.gauge"] = JsonSerializer.Serialize(new[] { new object[] { new { state = "5", last_changed = now.AddHours(-24) }, new { state = "7", last_changed = now.AddMinutes(-90) } } });
        says[Forecasts + " hourly"] = JsonSerializer.Serialize(new { changed_states = Array.Empty<object>(), service_response = new Dictionary<string, object> { ["weather.home"] = new { forecast = Enumerable.Range(0, 48).Select(h => new { datetime = now.AddHours(h), temperature = 19.5, wind_speed = 5, precipitation = 0.2 }) } } });
        says[Forecasts + " daily"] = JsonSerializer.Serialize(new { service_response = new Dictionary<string, object> { ["weather.home"] = new { forecast = Enumerable.Range(0, 6).Select(d => new { datetime = now.AddDays(d), temperature = 31, templow = 15 }) } } });
    }

    private async Task<(Arrangement Foyer, HttpClient Alex)> StartAsync(bool chosen = true, params string[] extra)
    {
        var foyer = await Arrangement.StartAsync(services, split: false, null, extra);
        var alex = await foyer.ApiAsync("parent");
        Furnish(foyer);
        await PutAsync(alex, "/v1/connections/home-assistant", new { address = "http://192.168.1.20:8123", token = Outside.HouseToken });
        await PutAsync(alex, "/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow" });
        if (chosen) await PutAsync(alex, "/v1/weather/source", Chosen());
        return (foyer, alex);
    }

    private static object Chosen(bool fillIn = false, string? rain = "sensor.gauge") => new { kind = "WEATHER_SOURCE_KIND_HOME_ASSISTANT", weather = "weather.home", rainSensor = rain ?? "", fillIn };

    /// <summary>Two megabytes: one that has a few thousand things.</summary>
    [Theory, InlineData(1, false), InlineData(4, true)]
    [Setting("home.house_list_size")]
    public async Task A_large_houses_list_is_read_up_to_the_size_that_was_said(int megabytes, bool there)
    {
        var (foyer, alex) = await StartAsync(chosen: false, "--Home:HouseListSize=" + (megabytes << 20));
        await using var _ = foyer;
        using var __ = alex;
        foyer.Outside.HouseSays["/api/states"] = JsonSerializer.Serialize(new[] { new { entity_id = "sensor.long", state = new string('9', 2 << 20) } });
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var house = scope.ServiceProvider.GetRequiredService<Foyer.Host.Connections.HomeAssistantLink>();
        if (there) using (var all = await house.StatesAsync(Ct)) Assert.Equal(1, all!.RootElement.GetArrayLength());
        else await Assert.ThrowsAsync<Foyer.Host.Connections.ConnectionException>(() => house.StatesAsync(Ct));
    }

    [Fact]
    public async Task With_home_assistant_chosen_nothing_leaves_the_house()
    {
        var (foyer, alex) = await StartAsync(chosen: false);
        await using var _ = foyer;
        using var __ = alex;
        // Connected, it isn't assumed that Open-Meteo may be asked.
        await Worker(foyer).RoundAsync(Ct);
        Assert.Empty(foyer.Weather.Asked);

        await PutAsync(alex, "/v1/weather/source", Chosen());
        await FetchAsync(foyer);
        Assert.Empty(foyer.Weather.Asked);
        var weather = await ReadAsync(alex);
        Assert.Equal(("WEATHER_SOURCE_KIND_HOME_ASSISTANT", "Weather from your Home Assistant: Weather by Someone"), (weather.GetProperty("source").GetString(), weather.GetProperty("credit").GetString()));
        var ahead = weather.GetProperty("hours").EnumerateArray().Last(h => h.GetProperty("at").GetDateTimeOffset() < DateTimeOffset.UtcNow.AddHours(5));
        Assert.Equal((19.5, 18.0), (ahead.GetProperty("temperatureC").GetDouble(), ahead.GetProperty("windKmh").GetDouble()));
        // Left out, not nought.
        foreach (var name in (string[])["gustKmh", "humidityPct", "rainChancePct", "et0Mm"]) Assert.False(ahead.TryGetProperty(name, out var there) && there.ValueKind != JsonValueKind.Null, name);
        // The gauge rose by 2 mm an hour and a half ago.
        Assert.Contains(weather.GetProperty("hours").EnumerateArray(), h => h.TryGetProperty("rainMm", out var mm) && mm.ValueKind == JsonValueKind.Number && mm.GetDouble() == 2);
        var later = weather.GetProperty("days").EnumerateArray().Last();
        Assert.Equal((31, 15, true), (later.GetProperty("maxC").GetDouble(), later.GetProperty("minC").GetDouble(), later.GetProperty("et0Rough").GetBoolean()));

        var place = (await ReadAsync(alex, "/v1/weather/place")).GetProperty("place");
        Assert.Equal(["the chance of rain", "gusts", "humidity"], place.GetProperty("missing").EnumerateArray().Select(m => m.GetString()));
        using var browser = await foyer.SignInAsync("alex");
        Assert.Contains("Nothing about where home is leaves the house.", await browser.GetStringAsync("/weather/place", Ct), StringComparison.Ordinal);
        Assert.Contains("From your Home Assistant.", await browser.GetStringAsync("/weather", Ct), StringComparison.Ordinal);
        // Foyer called one service and no other.
        Assert.Equal([Forecasts], foyer.Outside.Heard.Select(h => h.Path).Where(p => p.StartsWith("/api/services", StringComparison.Ordinal)).Distinct());
    }

    [Fact]
    public async Task Open_meteo_fills_in_only_when_told_to()
    {
        var (foyer, alex) = await StartAsync(chosen: false);
        await using var _ = foyer;
        using var __ = alex;
        await PutAsync(alex, "/v1/weather/source", Chosen(fillIn: true));
        await FetchAsync(foyer, "last_ok_at IS NOT NULL AND climate_to IS NOT NULL");
        Assert.Equal(2, foyer.Weather.Asked.Count);
        var hour = (await ReadAsync(alex)).GetProperty("hours").EnumerateArray().Last(h => h.GetProperty("at").GetDateTimeOffset() < DateTimeOffset.UtcNow.AddHours(5));
        // Its own temperature, and the other's gusts.
        Assert.Equal((19.5, 25.6), (hour.GetProperty("temperatureC").GetDouble(), hour.GetProperty("gustKmh").GetDouble()));
        Assert.Contains("Open-Meteo.com", (await ReadAsync(alex)).GetProperty("credit").GetString(), StringComparison.Ordinal);

        // It not answering costs only what it fills in.
        foyer.Weather.Instead = (HttpStatusCode.InternalServerError, "");
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "trouble LIKE 'Open-Meteo%' AND failures = 0");
        Assert.NotEmpty((await ReadAsync(alex)).GetProperty("hours").EnumerateArray());
    }

    [Theory]
    [InlineData("silent", "Home Assistant isn't answering.")]
    [InlineData("refused", "Home Assistant doesn't accept Foyer's token any more. Connect it again.")]
    [InlineData("removed", "Home Assistant doesn't have weather.home any more. Choose another.")]
    [InlineData("disconnected", "Home Assistant isn't connected to Foyer any more.")]
    public async Task What_went_wrong_is_said_and_the_old_weather_stays(string what, string said)
    {
        var (foyer, alex) = await StartAsync();
        await using var _ = foyer;
        using var __ = alex;
        await FetchAsync(foyer);
        if (what == "silent") foyer.Outside.Answering = false;
        else if (what == "refused") foyer.Outside.HouseTokenGood = false;
        else if (what == "removed") Assert.True(foyer.Outside.HouseSays.TryRemove("/api/states/weather.home", out var gone));
        else (await alex.DeleteAsync("/v1/connections/home-assistant", Ct)).EnsureSuccessStatusCode();
        await DoAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now() - interval '7 hours', hours_at = now() - interval '7 hours', next_fetch_at = now()");
        await FetchAsync(foyer, "failures = 1");
        var weather = await ReadAsync(alex);
        Assert.Equal((said, true), (weather.GetProperty("trouble").GetString(), weather.GetProperty("stale").GetBoolean()));
        Assert.NotEmpty(weather.GetProperty("hours").EnumerateArray());
        using var browser = await foyer.SignInAsync("alex");
        var page = WebUtility.HtmlDecode(await browser.GetStringAsync("/weather", Ct));
        Assert.Contains("Weather from 7 hours ago", page, StringComparison.Ordinal);
        Assert.Contains(said, page, StringComparison.Ordinal);
        Assert.Contains(said, WebUtility.HtmlDecode(await browser.GetStringAsync("/weather/place", Ct)), StringComparison.Ordinal);
        Assert.Empty(foyer.Weather.Asked);
    }

    [Fact]
    public async Task A_sensor_that_stops_is_named_and_the_forecast_goes_on()
    {
        var (foyer, alex) = await StartAsync();
        await using var _ = foyer;
        using var __ = alex;
        Assert.True(foyer.Outside.HouseSays.TryRemove("/api/states/sensor.gauge", out var gone));
        // The server's own round may have asked before it went.
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "trouble LIKE '%sensor.gauge%'");
        var weather = await ReadAsync(alex);
        Assert.Contains("sensor.gauge", weather.GetProperty("trouble").GetString(), StringComparison.Ordinal);
        Assert.NotEmpty(weather.GetProperty("hours").EnumerateArray());
    }

    [Fact]
    public async Task A_gauge_that_died_silently_is_named_and_its_last_word_isnt_no_rain()
    {
        var (foyer, alex) = await StartAsync(chosen: false);
        await using var _ = foyer;
        using var __ = alex;
        // It still says 7, as Home Assistant keeps the last thing it heard.
        foyer.Outside.HouseSays["/api/states/sensor.gauge"] = JsonSerializer.Serialize(new { entity_id = "sensor.gauge", state = "7", last_reported = DateTimeOffset.UtcNow.AddDays(-9), attributes = new { unit_of_measurement = "mm" } });
        // Chosen only now, so the server's own round can't have heard it while it was well, and kept that rain.
        await PutAsync(alex, "/v1/weather/source", Chosen());
        await FetchAsync(foyer, "trouble LIKE '%sensor.gauge%'");
        var weather = await ReadAsync(alex);
        Assert.Contains("sensor.gauge hasn't reported since", weather.GetProperty("trouble").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(weather.GetProperty("hours").EnumerateArray(), h => h.GetProperty("at").GetDateTimeOffset() < DateTimeOffset.UtcNow.AddHours(-1) && h.TryGetProperty("rainMm", out var mm) && mm.ValueKind == JsonValueKind.Number);

        // A day without a word is only a dry one: nothing is said, and nought isn't assumed.
        foyer.Outside.HouseSays["/api/states/sensor.gauge"] = JsonSerializer.Serialize(new { entity_id = "sensor.gauge", state = "7", last_updated = DateTimeOffset.UtcNow.AddDays(-1), attributes = new { unit_of_measurement = "mm" } });
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "trouble = ''");
    }

    [Theory]
    [InlineData("hourly")]
    [InlineData("daily")]
    public async Task A_forecast_it_failed_to_give_once_isnt_forgotten(string kind)
    {
        var (foyer, alex) = await StartAsync();
        await using var _ = foyer;
        using var __ = alex;
        await FetchAsync(foyer);
        var (hours, days) = ((await ReadAsync(alex)).GetProperty("hours").GetArrayLength(), (await ReadAsync(alex)).GetProperty("days").GetArrayLength());
        Assert.True(foyer.Outside.HouseSays.TryRemove($"{Forecasts} {kind}", out var gone));
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "trouble LIKE '%didn''t give%'");
        var weather = await ReadAsync(alex);
        Assert.InRange(weather.GetProperty("hours").GetArrayLength(), hours - 1, hours + 1);
        Assert.InRange(weather.GetProperty("days").GetArrayLength(), days - 1, days + 1);
        Assert.Equal(31, weather.GetProperty("days").EnumerateArray().Last().GetProperty("maxC").GetDouble());
    }

    /// <summary>The days came and the hours didn't, or the other way about: what was kept is as old as it was, and says so.</summary>
    [Theory]
    [InlineData("hourly")]
    [InlineData("daily")]
    public async Task What_was_kept_isnt_said_to_be_new(string kind)
    {
        var (foyer, alex) = await StartAsync();
        await using var _ = foyer;
        using var __ = alex;
        await FetchAsync(foyer);
        Assert.True(foyer.Outside.HouseSays.TryRemove($"{Forecasts} {kind}", out var gone));
        var hourly = kind == "hourly";
        // The days are for hotter weather now. Only their temperature: the 31st is a day too.
        if (hourly) foyer.Outside.HouseSays[Forecasts + " daily"] = foyer.Outside.HouseSays[Forecasts + " daily"].Replace("\"temperature\":31", "\"temperature\":36", StringComparison.Ordinal);
        await DoAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now() - interval '7 hours', hours_at = now() - interval '7 hours', next_fetch_at = now()");
        await FetchAsync(foyer, "trouble LIKE '%didn''t give%'");
        var weather = await ReadAsync(alex);
        double Old(string name) => (DateTimeOffset.UtcNow - weather.GetProperty(name).GetDateTimeOffset()).TotalHours;
        var (kept, given) = hourly ? ("hoursFetchedAt", "daysFetchedAt") : ("daysFetchedAt", "hoursFetchedAt");
        Assert.InRange(Old(kept), 6.9, 7.1);
        Assert.InRange(Old(given), -0.1, 0.1);
        Assert.InRange(Old("fetchedAt"), 6.9, 7.1);
        Assert.True(weather.GetProperty("stale").GetBoolean());
        using var browser = await foyer.SignInAsync("alex");
        Assert.Contains(hourly ? "By the hour: Weather from 7 hours ago" : "Weather from 7 hours ago", WebUtility.HtmlDecode(await browser.GetStringAsync("/weather", Ct)), StringComparison.Ordinal);
        if (!hourly) return;
        // Tomorrow is as the days have it, not added up from the hours before.
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(10)).AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(36, weather.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("day").GetString() == tomorrow).GetProperty("maxC").GetDouble());

        // Once the hours come again, all of it is new.
        Furnish(foyer);
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "trouble = '' AND hours_at > now() - interval '1 minute'");
        Assert.False((await ReadAsync(alex)).GetProperty("stale").GetBoolean());
    }

    [Fact]
    public async Task A_forecast_that_has_stopped_is_refused()
    {
        var (foyer, alex) = await StartAsync();
        await using var _ = foyer;
        using var __ = alex;
        await FetchAsync(foyer);
        var old = HouseRules.Hour(DateTimeOffset.UtcNow).AddDays(-3);
        foyer.Outside.HouseSays[Forecasts + " hourly"] = JsonSerializer.Serialize(new { service_response = new Dictionary<string, object> { ["weather.home"] = new { forecast = Enumerable.Range(0, 48).Select(h => new { datetime = old.AddHours(h), temperature = 40 }) } } });
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "failures = 1");
        var weather = await ReadAsync(alex);
        Assert.Equal("weather.home's forecast isn't for now: it may have stopped.", weather.GetProperty("trouble").GetString());
        Assert.DoesNotContain(weather.GetProperty("hours").EnumerateArray(), h => h.TryGetProperty("temperatureC", out var t) && t.GetDouble() == 40);
    }

    [Fact]
    public async Task Where_home_assistant_has_home_is_seen_only_rounded_and_used_only_when_told()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        Furnish(foyer);
        await PutAsync(alex, "/v1/connections/home-assistant", new { address = "http://192.168.1.20:8123", token = Outside.HouseToken });
        var offered = (await ReadAsync(alex, "/v1/weather/house")).ToString();
        Assert.Contains("-30.1", offered, StringComparison.Ordinal);
        Assert.DoesNotContain("30.05", offered, StringComparison.Ordinal);
        Assert.DoesNotContain("light.kitchen", offered, StringComparison.Ordinal);
        Assert.DoesNotContain("sensor.old_vane", offered, StringComparison.Ordinal);
        using var browser = await foyer.SignInAsync("alex");
        var page = await browser.GetStringAsync("/weather/place", Ct);
        Assert.Contains("Use that", page, StringComparison.Ordinal);
        Assert.DoesNotContain("30.05", page, StringComparison.Ordinal);
        Assert.False((await ReadAsync(alex, "/v1/weather/place")).TryGetProperty("place", out var none) && none.ValueKind != JsonValueKind.Null);

        using var used = await PostAsync(browser, "/weather/place/house");
        Assert.Equal("/weather/place?saved=1", used.Headers.Location?.ToString());
        var place = (await ReadAsync(alex, "/v1/weather/place")).GetProperty("place");
        Assert.Equal(("Our place", -30.1, 150.0, 400), (place.GetProperty("town").GetString(), place.GetProperty("latitude").GetDouble(), place.GetProperty("longitude").GetDouble(), place.GetProperty("elevationM").GetInt32()));
    }

    [Fact]
    public async Task The_source_and_the_frosts_are_chosen_on_the_page_by_an_adult()
    {
        var (foyer, alex) = await StartAsync(chosen: false);
        await using var _ = foyer;
        using var __ = alex;
        using var browser = await foyer.SignInAsync("alex");
        using var wrong = await PostAsync(browser, "/weather/place", ("_handler", "source"), ("From.Weather", "weather.nothing"));
        Assert.Contains("Choose another.", await wrong.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using var right = await PostAsync(browser, "/weather/place", ("_handler", "source"), ("From.Weather", "weather.home"), ("From.Rain", "sensor.gauge"));
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        using var frosts = await PostAsync(browser, "/weather/place", ("_handler", "correct"), ("Correct.Height", "400"), ("Correct.Climate", "4"), ("Correct.First", "1 June"), ("Correct.Last", "20 Aug"));
        Assert.Equal(HttpStatusCode.Redirect, frosts.StatusCode);
        await FetchAsync(foyer);
        var weather = await ReadAsync(alex);
        Assert.Equal(("CLIMATE_COOL_TEMPERATE", "06-01", "08-20"), (weather.GetProperty("climate").GetString(), weather.GetProperty("usualFirstFrost").GetString(), weather.GetProperty("usualLastFrost").GetString()));
        Assert.Equal("sensor.gauge", (await ReadAsync(alex, "/v1/weather/place")).GetProperty("place").GetProperty("source").GetProperty("rainSensor").GetString());

        using var robin = await foyer.ApiAsync("child");
        using var helper = await foyer.AssistantAsync("parent");
        foreach (var someone in new[] { robin, helper })
        {
            Assert.False((await someone.GetAsync("/v1/weather/house", Ct)).IsSuccessStatusCode);
            Assert.False((await someone.PutAsJsonAsync("/v1/weather/source", new { kind = "WEATHER_SOURCE_KIND_OPEN_METEO" }, Ct)).IsSuccessStatusCode);
        }
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient browser, string to, params (string Name, string Value)[] fields)
    {
        var token = System.Text.RegularExpressions.Regex.Match(await browser.GetStringAsync("/weather/place", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await browser.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Name, f.Value))]), Ct);
    }
}
