using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Host.Weather;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0027: moving home changes nothing until an adult says so, loses nothing, and can be taken back.</summary>
public sealed partial class MovingTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Day(int ahead) => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(ahead)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static object Fernmere(int ahead = 30, string zone = "Australia/Brisbane") => new { town = "Fernmere, Queensland", latitude = -27.04, longitude = 152.96, timeZone = zone, day = Day(ahead) };

    private static async Task<JsonElement> SendAsync(HttpClient api, HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var answer = await api.SendAsync(request, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.StatusCode == expected, $"{(int)answer.StatusCode} {said}");
        return said.Length == 0 ? default : JsonDocument.Parse(said).RootElement.Clone();
    }

    private static Task<JsonElement> MovingAsync(HttpClient api) => SendAsync(api, HttpMethod.Get, "/v1/moving");
    private static async Task DoAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string> AskAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task UntilAsync(Arrangement foyer, string sql, string expected)
    {
        var worker = foyer.Front.Services.GetRequiredService<WeatherWorker>();
        await worker.RoundAsync(Ct);
        for (var i = 0; i < 100 && await AskAsync(foyer, sql) != expected; i++) await Task.Delay(100, Ct);
        Assert.Equal(expected, await AskAsync(foyer, sql));
    }

    private static async Task HomeAsync(Arrangement foyer, HttpClient api)
    {
        await SendAsync(api, HttpMethod.Put, "/v1/weather/place", new { latitude = -30.05, longitude = 150.04, town = "Mallee Hollow, Queensland", elevationM = 412 });
        await UntilAsync(foyer, "SELECT count(*) FROM home.weather_place WHERE last_ok_at IS NOT NULL AND climate_to IS NOT NULL", "1");
    }

    private const string PastWeather = "SELECT md5(string_agg(h::text, ',' ORDER BY at)) FROM home.weather_hours h WHERE at <= ";

    [Fact]
    public async Task Changed_over_and_taken_back_with_the_weather_of_each()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var sam = await foyer.SignInAsync("sam");
        await HomeAsync(foyer, alex);
        // A day from long before, that no answer goes back to.
        await DoAsync(foyer, "INSERT INTO home.weather_days (day, max_c, hours, forecast, et0_rough) VALUES (current_date - 40, 31.4, 24, false, false)");

        // Not moving: there's nothing to see before it, and the page says so where a move begins.
        using (var early = await sam.GetAsync("/moving/preview", Ct)) Assert.Equal((HttpStatusCode.Redirect, "/moving"), (early.StatusCode, new Uri(foyer.Address, early.Headers.Location!).AbsolutePath));

        await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere());
        // What it's like there is learned before the day, and nothing else has changed.
        await UntilAsync(foyer, "SELECT count(*) FROM home.homes WHERE climate_to IS NOT NULL AND look_at IS NULL AND name = 'Fernmere'", "1");
        Assert.Equal("Mallee Hollow, Queensland", await AskAsync(foyer, "SELECT town FROM home.weather_place"));
        var look = await SendAsync(alex, HttpMethod.Get, "/v1/moving/preview");
        Assert.Equal(["Home", "Time", "Weather", "Climate", "Frost"], look.GetProperty("groups")[0].GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("what").GetString()));
        Assert.Equal("Mallee Hollow, Queensland", await AskAsync(foyer, "SELECT town FROM home.weather_place"));
        var (id, to) = (look.GetProperty("move").GetProperty("id").GetString(), look.GetProperty("move").GetProperty("to").GetProperty("id").GetString());

        // The other adult may say so.
        var page = await sam.GetStringAsync("/moving/preview", Ct);
        Assert.Contains($"value=\"{to}\"", page, StringComparison.Ordinal);
        var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        using (var said = await sam.PostAsync("/moving/switch", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["id"] = id!, ["to"] = to! }), Ct)) Assert.Equal("/moving", said.Headers.Location?.OriginalString);
        Assert.Contains("Welcome to Fernmere", await sam.GetStringAsync("/moving", Ct), StringComparison.Ordinal);
        Assert.Equal("sam", (await MovingAsync(alex)).GetProperty("move").GetProperty("switchedBy").GetString(), ignoreCase: true);
        var at = await AskAsync(foyer, "SELECT to_char(switched_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US+00') FROM home.moves");
        var before = await AskAsync(foyer, $"{PastWeather}'{at}'");
        Assert.NotEqual("", before);
        await UntilAsync(foyer, "SELECT count(*) FROM home.weather_place WHERE last_ok_at IS NOT NULL AND town = 'Fernmere, Queensland' AND climate_to IS NOT NULL", "1");
        Assert.Contains(foyer.Weather.Asked, r => r.RequestUri!.Host == "api.open-meteo.com" && r.RequestUri.Query.Contains("latitude=-27.0", StringComparison.Ordinal));
        // The answer went back a week, and what was written down at the old home is as it was.
        Assert.Equal(before, await AskAsync(foyer, $"{PastWeather}'{at}'"));
        Assert.Equal("1", await AskAsync(foyer, "SELECT count(*) FROM home.weather_days WHERE day = current_date - 40"));
        Assert.NotEqual("0", await AskAsync(foyer, $"SELECT count(*) FROM home.weather_hours WHERE at > '{at}'"));
        var now = await MovingAsync(alex);
        Assert.Equal(["Fernmere", "Mallee Hollow"], now.GetProperty("homes").EnumerateArray().Select(h => h.GetProperty("name").GetString()));
        var lived = (await SendAsync(alex, HttpMethod.Get, "/v1/moving/homes/" + now.GetProperty("homes")[1].GetProperty("id").GetString())).GetProperty("home");
        Assert.Equal(("CLIMATE_WARM_TEMPERATE", "Australia/Brisbane"), (lived.GetProperty("climate").GetString(), lived.GetProperty("timeZone").GetString()));

        // Putting right where the new home is takes only the new home's weather with it.
        // It's asked for again at once, so nothing answers until what went has been seen.
        foyer.Weather.Instead = (HttpStatusCode.ServiceUnavailable, "");
        await SendAsync(alex, HttpMethod.Put, "/v1/weather/place", new { latitude = -27.2, longitude = 152.96, town = "Fernmere, Queensland" });
        Assert.Equal((before, "0"), (await AskAsync(foyer, $"{PastWeather}'{at}'"), await AskAsync(foyer, $"SELECT count(*) FROM home.weather_hours WHERE at > '{at}'")));
        foyer.Weather.Instead = null;

        // And the first may take it back.
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id });
        Assert.Equal(("Mallee Hollow, Queensland", "400", "12"), (await AskAsync(foyer, "SELECT town FROM home.weather_place"), await AskAsync(foyer, "SELECT elevation_m FROM home.weather_place"), await AskAsync(foyer, "SELECT count(*) FROM home.climate_months")));
        Assert.Equal(before, await AskAsync(foyer, $"{PastWeather}'{at}'"));
        Assert.False((await MovingAsync(alex)).GetProperty("move").TryGetProperty("switchedAt", out _));
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id }, HttpStatusCode.BadRequest);
        // It's still to come, and what was put right of it is kept for then.
        Assert.Equal("-272", await AskAsync(foyer, "SELECT latitude_tenths FROM home.homes WHERE name = 'Fernmere'"));
        await SendAsync(alex, HttpMethod.Delete, "/v1/moving/plan");
        Assert.Equal(("0", "0"), (await AskAsync(foyer, "SELECT count(*) FROM home.homes"), await AskAsync(foyer, "SELECT count(*) FROM home.moves")));
    }

    [Fact]
    public async Task Another_time_zone_is_refused_and_the_homes_isnt_changed()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        var no = await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere(zone: "Australia/Perth"), HttpStatusCode.BadRequest);
        Assert.Contains("can’t move a home to another time zone yet", no.ToString(), StringComparison.Ordinal);
        Assert.Equal("0", await AskAsync(foyer, "SELECT count(*) FROM home.moves"));

        // Nor when the home's own clock was changed between planning and the day.
        var move = (await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere())).GetProperty("move");
        await SendAsync(alex, HttpMethod.Put, "/v1/settings/home.time_zone", new { value = "Australia/Perth" });
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id = move.GetProperty("id").GetString(), to = move.GetProperty("to").GetProperty("id").GetString() }, HttpStatusCode.BadRequest);
        Assert.Equal("0", await AskAsync(foyer, "SELECT count(*) FROM home.moves WHERE switched_at IS NOT NULL"));
    }

    [Fact]
    public async Task Whats_switched_is_what_was_shown_and_only_by_an_adult_while_theres_time()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.ApiAsync("parent");
        using var kit = await foyer.ApiAsync("child");
        foreach (var path in (string[])["/v1/moving", "/v1/moving/preview"]) await SendAsync(kit, HttpMethod.Get, path, expected: HttpStatusCode.Forbidden);
        var first = (await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", Fernmere())).GetProperty("move");
        var (id, shown) = (first.GetProperty("id").GetString(), first.GetProperty("to").GetProperty("id").GetString());
        // Another day is the same home; another place isn't.
        var later = (await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", new { day = Day(40), name = "The new place", nowName = "The old place" })).GetProperty("move");
        Assert.Equal((id, shown, "The new place", "The old place"), (later.GetProperty("id").GetString(), later.GetProperty("to").GetProperty("id").GetString(), later.GetProperty("to").GetProperty("name").GetString(), later.GetProperty("from").GetProperty("name").GetString()));
        var other = (await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", new { town = "Otter Bay, Queensland", latitude = -25, longitude = 152, timeZone = "Australia/Brisbane", day = Day(1) })).GetProperty("move");
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to = shown }, HttpStatusCode.BadRequest);
        await SendAsync(kit, HttpMethod.Post, "/v1/moving:switch", new { id, to = other.GetProperty("to").GetProperty("id").GetString() }, HttpStatusCode.Forbidden);
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:switch", new { id, to = other.GetProperty("to").GetProperty("id").GetString() });
        // A home with no weather wasn't given any.
        Assert.Equal("0", await AskAsync(foyer, "SELECT source FROM home.weather_place"));

        await DoAsync(foyer, "UPDATE home.moves SET switched_at = switched_at - interval '16 days'");
        await DoAsync(foyer, "UPDATE home.homes SET from_at = from_at - interval '16 days' WHERE from_at IS NOT NULL");
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id }, HttpStatusCode.BadRequest);
        // Longer, when they say so.
        await SendAsync(alex, HttpMethod.Put, "/v1/settings/home.move_take_back", new { value = "30" });
        await SendAsync(alex, HttpMethod.Post, "/v1/moving:takeBack", new { id });
        Assert.Equal("0", await AskAsync(foyer, "SELECT count(*) FROM home.weather_place"));

        foreach (var (body, field) in new (object, string)[] { (new { day = Day(-3) }, "day"), (new { day = Day(900) }, "day"), (new { day = "" }, "day"), (new { day = Day(3), name = "The old place" }, "name"), (new { day = Day(3), townId = "nowhere" }, "town_id") })
            Assert.Contains($"\"{field}\"", (await SendAsync(alex, HttpMethod.Put, "/v1/moving/plan", body, HttpStatusCode.BadRequest)).ToString(), StringComparison.Ordinal);
    }
}
