using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Weather;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0015: the weather is Foyer's, only a rough place goes out, and old weather is never shown as now.</summary>
public sealed class WeatherTests(Services services)
{
    private static readonly object Hollow = new { latitude = -30.0512, longitude = 150.0444, town = "Mallee Hollow", elevationM = 412 };
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> SayAsync(HttpClient api, object place)
    {
        using var answer = await api.PutAsJsonAsync("/v1/weather/place", place, Ct);
        var said = await answer.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(answer.IsSuccessStatusCode, said.ToString());
        return said.GetProperty("place");
    }

    private static Task<JsonElement> ReadAsync(HttpClient api) => api.GetFromJsonAsync<JsonElement>("/v1/weather", Ct);

    private static WeatherWorker Worker(Arrangement foyer, string part = "foyer") => foyer.Of(part).Services.GetServices<IHostedService>().OfType<WeatherWorker>().Single();

    private static async Task DoAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Has it fetched now. The server's own worker may get to it first, which is as good.</summary>
    private static async Task FetchAsync(Arrangement foyer, string until)
    {
        await Worker(foyer).RoundAsync(Ct);
        for (var i = 0; i < 100 && await CountAsync(foyer, $"SELECT count(*) FROM home.weather_place WHERE {until}") == 0; i++) await Task.Delay(100, Ct);
        Assert.Equal(1, await CountAsync(foyer, $"SELECT count(*) FROM home.weather_place WHERE {until}"));
    }

    private const string Fetched = "last_ok_at IS NOT NULL AND climate_to IS NOT NULL";

    private static async Task<HttpResponseMessage> PostAsync(HttpClient browser, string from, string to, params (string Name, string Value)[] fields)
    {
        var page = await browser.GetStringAsync(from, Ct);
        var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        return await browser.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Name, f.Value))]), Ct);
    }

    [Fact]
    [Setting("home.weather_refresh"), Setting("home.house_weather_refresh"), Setting("home.weather_kept")]
    public async Task How_often_its_fetched_and_how_long_its_kept_is_as_whoever_runs_Foyer_says()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Home:WeatherRefresh=01:00:00", "--Home:HouseWeatherRefresh=00:15:00", "--Home:WeatherKept=100");
        using var alex = await foyer.ApiAsync("parent");
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        await DoAsync(foyer, "INSERT INTO home.weather_hours (at, forecast) SELECT date_trunc('hour', now()) - make_interval(days => d), false FROM unnest(ARRAY[90, 101]) d");
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "next_fetch_at BETWEEN now() + interval '55 minutes' AND now() + interval '71 minutes'");
        for (var i = 0; i < 100 && await CountAsync(foyer, "SELECT count(*) FROM home.weather_hours WHERE at < now() - interval '30 days'") != 1; i++) await Task.Delay(100, Ct);
        Assert.Equal(1, await CountAsync(foyer, "SELECT count(*) FROM home.weather_hours WHERE at < now() - interval '30 days'"));

        // From Home Assistant, sooner. Only taken here, so there's nothing for the fetching to say of it.
        await DoAsync(foyer, $"UPDATE home.weather_place SET source = {Foyer.Host.Data.WeatherPlaceEntity.HomeAssistant}, house_weather = 'weather.home', next_fetch_at = now()");
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WeatherStore>().ClaimAsync(Ct);
        Assert.Equal(1, await CountAsync(foyer, "SELECT count(*) FROM home.weather_place WHERE next_fetch_at BETWEEN now() + interval '14 minutes' AND now() + interval '26 minutes'"));
    }

    [Fact]
    public async Task Nothing_is_fetched_until_an_adult_says_where()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        await Worker(foyer).RoundAsync(Ct);
        Assert.Empty(foyer.Weather.Asked);
        Assert.False((await ReadAsync(alex)).TryGetProperty("hasPlace", out var has) && has.GetBoolean());

        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        var weather = await ReadAsync(alex);
        Assert.Equal(("Mallee Hollow", "CLIMATE_WARM_TEMPERATE", "07-11", "07-20"), (weather.GetProperty("town").GetString(), weather.GetProperty("climate").GetString(), weather.GetProperty("usualFirstFrost").GetString(), weather.GetProperty("usualLastFrost").GetString()));
        Assert.Equal(12, weather.GetProperty("usual").GetArrayLength());
        Assert.Equal(21.5, weather.GetProperty("hours")[0].GetProperty("temperatureC").GetDouble());
        Assert.All(weather.GetProperty("days").EnumerateArray(), d => Assert.Equal(12, d.GetProperty("rainMm").GetDouble()));

        // It isn't due again for four hours.
        var asked = foyer.Weather.Asked.Count;
        Assert.Equal(2, asked);
        await Worker(foyer).RoundAsync(Ct);
        Assert.Equal(asked, foyer.Weather.Asked.Count);
    }

    [Fact]
    public async Task Only_two_rounded_numbers_and_a_height_go_out()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        var place = await SayAsync(alex, Hollow);
        Assert.Equal("−30.1, 150.0 and 400 m", place.GetProperty("sent").GetString());
        Assert.Equal((-30.1, 150.0, 400), (place.GetProperty("latitude").GetDouble(), place.GetProperty("longitude").GetDouble(), place.GetProperty("elevationM").GetInt32()));
        await FetchAsync(foyer, Fetched);
        Assert.Equal(["api.open-meteo.com", "archive-api.open-meteo.com"], foyer.Weather.Asked.Select(r => r.RequestUri!.Host));
        foreach (var request in foyer.Weather.Asked)
        {
            var asked = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            Assert.Equal(("-30.1", "150.0", "400"), (asked["latitude"], asked["longitude"], asked["elevation"]));
            Assert.Empty(asked.AllKeys.Except(["latitude", "longitude", "elevation", "hourly", "daily", "past_days", "forecast_days", "wind_speed_unit", "timeformat", "start_date", "end_date", "timezone"]));
            Assert.Contains(asked["timezone"], (string?[])[null, "auto"]);
            Assert.Equal(["User-Agent: home-weather/1"], request.Headers.Select(h => $"{h.Key}: {string.Join(' ', h.Value)}"));
            Assert.Null(request.Content);
        }
    }

    [Fact]
    public async Task A_town_is_found_in_foyers_own_list_and_nothing_goes_out()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var answer = await alex.PostAsJsonAsync("/v1/weather/towns:find", new { starts = "bris" }, Ct);
        var town = (await answer.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("towns")[0];
        Assert.Equal(("Brisbane", "Queensland"), (town.GetProperty("name").GetString(), town.GetProperty("state").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.PostAsJsonAsync("/v1/weather/towns:find", new { starts = "b" }, Ct)).StatusCode);
        Assert.Empty(foyer.Weather.Asked);

        // The same without any script, on the page.
        using var browser = await foyer.SignInAsync("alex");
        using var found = await PostAsync(browser, "/weather/place", "/weather/place", ("_handler", "find"), ("q", "bris"));
        var id = town.GetProperty("id").GetString()!;
        Assert.Contains($"value=\"{id}\"", await found.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        using var used = await PostAsync(browser, "/weather/place", "/weather/place/town", ("town", id));
        Assert.Equal("/weather/place?saved=1", used.Headers.Location?.ToString());
        Assert.Contains("Brisbane, Queensland", await browser.GetStringAsync("/weather/place", Ct), StringComparison.Ordinal);

        // One that isn't in it, with something wrong and then right.
        using var wrong = await PostAsync(browser, "/weather/place", "/weather/place", ("_handler", "point"), ("Point.Town", "Mallee Hollow"), ("Point.Latitude", "south"), ("Point.Longitude", "150"));
        var again = await wrong.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Between -90 and 90.", again, StringComparison.Ordinal);
        Assert.Contains("value=\"Mallee Hollow\"", again, StringComparison.Ordinal);
        using var right = await PostAsync(browser, "/weather/place", "/weather/place", ("_handler", "point"), ("Point.Town", "Mallee Hollow"), ("Point.Latitude", "-30.05"), ("Point.Longitude", "150"));
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        using var corrected = await PostAsync(browser, "/weather/place", "/weather/place", ("_handler", "correct"), ("Correct.Height", "640"), ("Correct.Climate", "4"));
        Assert.Equal(HttpStatusCode.Redirect, corrected.StatusCode);
        var place = (await alex.GetFromJsonAsync<JsonElement>("/v1/weather/place", Ct)).GetProperty("place");
        Assert.Equal(("Mallee Hollow", 650, "CLIMATE_COOL_TEMPERATE"), (place.GetProperty("town").GetString(), place.GetProperty("elevationM").GetInt32(), place.GetProperty("climate").GetString()));
    }

    [Fact]
    public async Task Two_containers_fetch_once()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        using var alex = await foyer.ApiAsync("parent");
        await SayAsync(alex, Hollow);
        await Task.WhenAll(new[] { "foyer", "alpha", "beta" }.Select(p => Worker(foyer, p).RoundAsync(Ct)));
        await FetchAsync(foyer, Fetched);
        Assert.Single(foyer.Weather.Asked, r => r.RequestUri!.AbsolutePath == "/v1/forecast");

        // A part's own container answers from what the other kept.
        await using var scope = foyer.Of("beta").Services.CreateAsyncScope();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal("Mallee Hollow", (await scope.ServiceProvider.GetRequiredService<IWeather>().GetAsync(today, today, Ct))?.Town);
    }

    [Fact]
    public async Task A_failed_fetch_keeps_the_old_weather_and_says_its_age()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        foyer.Weather.Instead = (HttpStatusCode.InternalServerError, "Sorry");
        await DoAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now() - interval '7 hours', hours_at = now() - interval '7 hours', next_fetch_at = now()");
        await FetchAsync(foyer, "failures = 1 AND next_fetch_at BETWEEN now() + interval '10 minutes' AND now() + interval '16 minutes'");
        var weather = await ReadAsync(alex);
        Assert.True(weather.GetProperty("stale").GetBoolean());
        Assert.InRange(weather.GetProperty("ageMinutes").GetInt32(), 419, 430);
        Assert.Equal(21.5, weather.GetProperty("hours")[0].GetProperty("temperatureC").GetDouble());
        using var browser = await foyer.SignInAsync("alex");
        Assert.Contains("Weather from 7 hours ago", await browser.GetStringAsync("/weather", Ct), StringComparison.Ordinal);

        // Told it asks too often, it waits for the ordinary time.
        foyer.Weather.Instead = (HttpStatusCode.TooManyRequests, "Slow down");
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "failures = 1 AND next_fetch_at > now() + interval '3 hours'");

        (foyer.Weather.Instead, foyer.Weather.Temperature) = (null, 11.5);
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
        await FetchAsync(foyer, "failures = 0 AND last_ok_at > now() - interval '1 minute'");
        Assert.All((await ReadAsync(alex)).GetProperty("hours").EnumerateArray(), h => Assert.Equal(11.5, h.GetProperty("temperatureC").GetDouble()));
    }

    [Fact]
    public async Task Half_an_answer_changes_nothing()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        var before = (await ReadAsync(alex)).GetProperty("hours").ToString();
        foyer.Weather.Temperature = 3;
        var whole = foyer.Weather.Forecast(DateTimeOffset.UtcNow);
        var failures = 0;
        foreach (var half in new[] { whole[..(whole.Length / 2)], whole.Replace("\"cloud_cover\":[40,", "\"cloud_cover\":[", StringComparison.Ordinal), new string(' ', (1 << 20) + 1) + whole })
        {
            foyer.Weather.Instead = (HttpStatusCode.OK, half);
            await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now()");
            await FetchAsync(foyer, $"failures = {++failures}");
            Assert.Equal(before, (await ReadAsync(alex)).GetProperty("hours").ToString());
        }
    }

    [Fact]
    public async Task Day_old_weather_is_called_old_everywhere()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var browser = await foyer.SignInAsync("alex");
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        Assert.Contains("The next two days", await browser.GetStringAsync("/weather", Ct), StringComparison.Ordinal);
        await DoAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now() - interval '25 hours', hours_at = now() - interval '25 hours'");
        var page = await browser.GetStringAsync("/weather", Ct);
        Assert.Contains("No weather since", page, StringComparison.Ordinal);
        Assert.DoesNotContain("The next two days", page, StringComparison.Ordinal);
        var weather = await ReadAsync(alex);
        Assert.True(weather.GetProperty("stale").GetBoolean());
        Assert.True(weather.GetProperty("ageMinutes").GetInt32() >= 1500);
    }

    [Fact]
    public async Task Clearing_the_place_removes_it_all()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        const string Kept = "SELECT (SELECT count(*) FROM home.weather_place) + (SELECT count(*) FROM home.weather_hours) + (SELECT count(*) FROM home.weather_days) + (SELECT count(*) FROM home.climate_months)";
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        // The same place by another name keeps its weather; somewhere else doesn't.
        await SayAsync(alex, new { latitude = -30.1, longitude = 150.0, town = "Home", elevationM = 400, climate = "CLIMATE_SUBTROPICAL" });
        Assert.True(await CountAsync(foyer, Kept) > 300);
        Assert.Equal("CLIMATE_SUBTROPICAL", (await ReadAsync(alex)).GetProperty("climate").GetString());
        await DoAsync(foyer, "UPDATE home.weather_place SET next_fetch_at = now() + interval '1 hour'");
        foyer.Weather.Instead = (HttpStatusCode.InternalServerError, "");
        await SayAsync(alex, new { latitude = -31.0, longitude = 150.0, town = "Away" });
        Assert.Equal(1, await CountAsync(foyer, Kept));

        (await alex.DeleteAsync("/v1/weather/place", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(0, await CountAsync(foyer, Kept));
        Assert.False((await alex.GetFromJsonAsync<JsonElement>("/v1/weather/place", Ct)).TryGetProperty("place", out var place) && place.ValueKind != JsonValueKind.Null);
    }

    /// <summary>The answer comes back to nobody: it isn't kept, and the past of a place that isn't home isn't asked for.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nothing_more_is_asked_about_a_place_that_isnt_home_any_more(bool moved)
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        foyer.Weather.Meanwhile = async () =>
        {
            foyer.Weather.Meanwhile = null;
            if (moved) await SayAsync(alex, new { latitude = -31.0, longitude = 150.0, town = "Away" });
            else (await alex.DeleteAsync("/v1/weather/place", Ct)).EnsureSuccessStatusCode();
        };
        await SayAsync(alex, Hollow);
        await Worker(foyer).RoundAsync(Ct);
        for (var i = 0; i < 100 && foyer.Weather.Asked.IsEmpty; i++) await Task.Delay(100, Ct);
        if (moved) await FetchAsync(foyer, Fetched);
        else await Task.Delay(500, Ct);
        Assert.Single(foyer.Weather.Asked, r => r.RequestUri!.Query.Contains("latitude=-30.1", StringComparison.Ordinal));
        Assert.Equal(moved ? 1 : 0, await CountAsync(foyer, "SELECT count(*) FROM home.weather_place"));
        if (!moved) Assert.Equal(0, await CountAsync(foyer, "SELECT count(*) FROM home.weather_hours"));
    }

    [Fact]
    public async Task The_same_town_chosen_again_keeps_what_was_put_right()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var answer = await alex.PostAsJsonAsync("/v1/weather/towns:find", new { starts = "bris" }, Ct);
        var town = (await answer.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("towns")[0];
        var townId = town.GetProperty("id").GetString();
        await SayAsync(alex, new { townId, elevationM = 650, climate = "CLIMATE_COOL_TEMPERATE" });
        var again = await SayAsync(alex, new { townId });
        Assert.Equal((650, "CLIMATE_COOL_TEMPERATE"), (again.GetProperty("elevationM").GetInt32(), again.GetProperty("climate").GetString()));
    }

    [Fact]
    public async Task A_child_reads_the_weather_and_cant_say_where_home_is()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var robin = await foyer.ApiAsync("child");
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        Assert.True((await ReadAsync(robin)).GetProperty("hasPlace").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await robin.GetAsync("/v1/weather/place", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await robin.PutAsJsonAsync("/v1/weather/place", Hollow, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await robin.DeleteAsync("/v1/weather/place", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await robin.PostAsJsonAsync("/v1/weather/towns:find", new { starts = "bris" }, Ct)).StatusCode);
        using var nobody = foyer.NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync("/v1/weather", Ct)).StatusCode);
    }

    [Fact]
    public async Task No_assistant_can_move_the_house()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        await SayAsync(alex, Hollow);
        using var helper = await foyer.AssistantAsync("parent");
        Assert.False((await helper.PutAsJsonAsync("/v1/weather/place", new { latitude = -31.0, longitude = 150.0, town = "Away" }, Ct)).IsSuccessStatusCode);
        Assert.False((await helper.DeleteAsync("/v1/weather/place", Ct)).IsSuccessStatusCode);
        Assert.False((await helper.GetAsync("/v1/weather/place", Ct)).IsSuccessStatusCode);
        Assert.Equal("Mallee Hollow", (await alex.GetFromJsonAsync<JsonElement>("/v1/weather/place", Ct)).GetProperty("place").GetProperty("town").GetString());
    }

    [Fact]
    public async Task The_credit_is_on_every_page_that_shows_weather()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var browser = await foyer.SignInAsync("alex");
        await SayAsync(alex, Hollow);
        await FetchAsync(foyer, Fetched);
        foreach (var path in new[] { "/weather", "/weather/place" })
        {
            var page = await browser.GetStringAsync(path, Ct);
            Assert.Contains("href=\"https://open-meteo.com/\"", page, StringComparison.Ordinal);
            Assert.Contains("Weather data by Open-Meteo.com", page, StringComparison.Ordinal);
        }

        Assert.Equal(("Weather data by Open-Meteo.com", "https://open-meteo.com/"), ((await ReadAsync(alex)).GetProperty("credit").GetString(), (await ReadAsync(alex)).GetProperty("creditUrl").GetString()));
    }
}
