using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Potager.Data;
using Potager.Notifications;

namespace Potager.IntegrationTests;

/// <summary>When to plant, by the climate, the usual frosts and the forecast.</summary>
public sealed partial class AdviceTests(Services services)
{
    private const string Guide = "/potager/v1/planting-guide", Months = "/potager/v1/plants:climateMonths", Use = "/potager/v1/plants:useClimateMonths";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")] private static partial Regex Token();
    [GeneratedRegex("name=\"_handler\" value=\"([^\"]+)\"")] private static partial Regex Handler();
    [GeneratedRegex("name=\"plant\" value=\"([^\"]+)\"( checked)?")] private static partial Regex Ticks();

    /// <summary>A home whose winters have ten frosts, so it's warm temperate, with every hour of the forecast at <paramref name="degrees"/>.</summary>
    private async Task<(Arrangement Foyer, HttpClient Api)> StartAsync(double degrees = 21.5, bool split = false)
    {
        var foyer = await Garden.StartAsync(services, split, ["potager"]);
        foyer.Weather.Temperature = degrees;
        var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 150 && ((string?)(await api.ReadAsync("/potager/v1/garden"))["weatherLine"] ?? "").Length == 0; i++) await Task.Delay(100, Ct);
        return (foyer, api);
    }

    private static async Task<JsonNode> OneAsync(HttpClient api, string plant) => (await api.ReadAsync("/potager/v1/plants")).All("plants").First(p => (string)p!["name"]! == plant)!;
    private static async Task<JsonNode> AdviceAsync(HttpClient api, string plant) => (await api.ReadAsync(Guide)).All("advice").First(p => (string)p!["plant"]!["name"]! == plant)!;
    private static Task<JsonNode> AddPlantAsync(HttpClient api, string name, object figures)
    {
        var plant = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(figures))!;
        (plant["name"], plant["chosen"], plant["sowFrom"], plant["sowTo"]) = (name, true, 1, 12);
        return api.AddAsync("/potager/v1/plants", plant);
    }

    [Fact]
    public async Task The_homes_months_are_offered_and_nothing_changes_until_theyre_used()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        // The family has changed the pumpkins'.
        var pumpkins = await OneAsync(api, "Pumpkins");
        pumpkins["sowTo"] = 1;
        (await api.PutAsJsonAsync("/potager/v1/plants/" + pumpkins["id"], pumpkins, Ct)).EnsureSuccessStatusCode();

        var tomatoes = await OneAsync(api, "Tomatoes");
        Assert.Equal((1, 12, "the subtropics"), ((int)tomatoes["sowFrom"]!, (int)tomatoes["sowTo"]!, (string)tomatoes["monthsFor"]!));
        Assert.Equal("", (string?)(await OneAsync(api, "Pumpkins"))["monthsFor"] ?? "");
        var offered = await api.ReadAsync(Months);
        Assert.Equal("a warm temperate climate", (string)offered["climate"]!);
        var plants = offered.All("plants");
        // Lettuce goes in all year in both.
        Assert.DoesNotContain(plants, p => (string)p!["plantName"]! == "Lettuce");
        Assert.Equal(["Pumpkins"], plants.Where(p => (bool?)p!["own"] ?? false).Select(p => (string)p!["plantName"]!));
        Assert.Equal(plants.Count - 1, (int)(await api.ReadAsync(Guide))["monthsToChange"]!);

        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Use, new { plantIds = new[] { (string)tomatoes["id"]! } }, Ct)).StatusCode);
        Assert.Equal(["plant_ids"], await (await api.PostAsJsonAsync(Use, new { }, Ct)).RefusedAsync());

        var beans = await api.PlantAsync("Beans");
        var used = (await api.AddAsync(Use, new { plantIds = new[] { (string)tomatoes["id"]!, beans } })).All("plants");
        Assert.Equal(["Beans", "Tomatoes"], used.Select(p => (string)p!["name"]!));
        tomatoes = await OneAsync(api, "Tomatoes");
        Assert.Equal((8, 12, "a warm temperate climate"), ((int)tomatoes["sowFrom"]!, (int)tomatoes["sowTo"]!, (string)tomatoes["monthsFor"]!));
        Assert.StartsWith("Months: The Seed Collection and Green Adelaide", (string)tomatoes["source"]!, StringComparison.Ordinal);
        Assert.Equal("These figures are for climbing beans.", (string)used[0]!["note"]!);
        // The rest are as they were, and asking twice does no harm.
        Assert.Equal(1, (int)(await OneAsync(api, "Pumpkins"))["sowTo"]!);
        Assert.Empty((await api.AddAsync(Use, new { plantIds = new[] { beans } })).All("plants"));
    }

    [Fact]
    public async Task The_months_page_works_as_a_plain_form()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        using var robin = await foyer.SignInAsync("robin");
        Assert.Contains("/potager/plants/months", await robin.GetStringAsync("/potager/plants", Ct), StringComparison.Ordinal);
        var page = await robin.GetStringAsync("/potager/plants/months", Ct);
        var ticks = Ticks().Matches(page);
        Assert.NotEmpty(ticks);
        Assert.All(ticks, t => Assert.True(t.Groups[2].Success));
        var fields = ticks.Take(2).Select(t => KeyValuePair.Create("plant", t.Groups[1].Value)).Append(new("__RequestVerificationToken", WebUtility.HtmlDecode(Token().Match(page).Groups[1].Value))).Append(new("_handler", Handler().Match(page).Groups[1].Value));
        using var answer = await robin.PostAsync("/potager/plants/months", new FormUrlEncodedContent(fields), Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal(ticks.Count - 2, (await api.ReadAsync(Months)).All("plants").Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_forecast_frost_holds_back_whats_tender_everywhere_it_shows(bool split)
    {
        var (foyer, api) = await StartAsync(degrees: 1, split);
        await using var _ = foyer;
        using var __ = api;
        var melons = await AddPlantAsync(api, "Melons", new { frost = "FROST_TENDER", start = "START_DIRECT" });
        await AddPlantAsync(api, "Kale", new { frost = "FROST_HARDY", start = "START_DIRECT" });
        var held = await AdviceAsync(api, "Melons");
        Assert.Equal("ADVICE_WAIT", (string)held["advice"]!);
        Assert.Contains("rost", (string)held["why"]!, StringComparison.Ordinal);
        Assert.Equal("ADVICE_NOW", (string)(await AdviceAsync(api, "Kale"))["advice"]!);
        // A packet of it says the same.
        await api.AddAsync("/potager/v1/seed-packets:add", new { packets = new[] { new { plantId = (string)melons["id"]! } } });
        Assert.Equal("ADVICE_WAIT", (string)Assert.Single((await api.ReadAsync("/potager/v1/seed-packets")).All("packets"))!["advice"]!);
    }

    [Fact]
    public async Task What_is_sown_again_comes_back_as_a_job()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await AddPlantAsync(api, "Rocket", new { frost = "FROST_HARDY", start = "START_DIRECT", sowEveryDays = 10 });
        var bed = await api.BedAsync();
        await api.PlantingAsync("Rocket", bed, 11, 30);
        var job = (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Single(j => (string)j!["title"]! == "Sow more rocket")!;
        Assert.Equal("The last lot went in 11 days ago", (string)job["detail"]!);
        Assert.True((bool)(await AdviceAsync(api, "Rocket"))["sowAgain"]!);
        // Ticked and not sown: another ten days.
        await api.AddAsync($"/potager/v1/jobs/{(string)job["id"]!}:done", new { });
        Assert.DoesNotContain((await api.ReadAsync("/potager/v1/jobs")).All("jobs"), j => (string)j!["title"]! == "Sow more rocket");
        Assert.False((bool?)(await AdviceAsync(api, "Rocket"))["sowAgain"] ?? false);
    }

    [Fact]
    public async Task A_bed_with_room_says_what_suits_it()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        // First by name, on the list and always in season, so they lead.
        await AddPlantAsync(api, "Aaa kale", new { family = "FAMILY_CABBAGE", start = "START_DIRECT", spacingFromCm = 30 });
        await AddPlantAsync(api, "Aab leeks", new { family = "FAMILY_ONION", start = "START_DIRECT", spacingFromCm = 10 });
        await AddPlantAsync(api, "Aac giants", new { start = "START_DIRECT", spacingFromCm = 900 });
        var bed = await api.BedAsync(also: new { name = "Long bed", widthCm = 100, lengthCm = 200 });
        async Task<string[]> SuitsAsync() => [.. (await api.ReadAsync(Guide)).All("suits").Single(s => (string)s!["bedId"]! == bed)!.All("plantNames").Select(n => (string)n!)];
        Assert.Equal(["Aaa kale", "Aab leeks"], (await SuitsAsync())[..2]);
        Assert.DoesNotContain("Aac giants", await SuitsAsync());
        // Its family has just been there.
        var kale = await api.PlantingAsync("Aaa kale", bed, 60, -5);
        await api.AddAsync($"/potager/v1/plantings/{kale}:finish", new { finishedOn = Garden.Day(-1), outcome = "OUTCOME_WELL" });
        Assert.DoesNotContain("Aaa kale", await SuitsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Frost_tonight_is_told_once_and_taken_back(bool split)
    {
        var (foyer, api) = await StartAsync(degrees: 1, split);
        await using var _ = foyer;
        using var __ = api;
        await ListenAsync(api, "potager.frost");
        // Nothing it would harm.
        Assert.Equal(0, await RunAsync<FrostNotices>(foyer));
        Assert.Null((await api.ReadAsync("/potager/v1/jobs"))["frost"]);
        var bed = await api.BedAsync();
        var planting = await api.PlantingAsync("Tomatoes", bed, 90, 10);
        Assert.Equal(1, await RunAsync<FrostNotices>(foyer));
        Assert.Equal(0, await RunAsync<FrostNotices>(foyer));
        Assert.Equal(("Frost's likely tonight (about 1°)", "Cover the tomatoes."), (foyer.Pushes.Sent.Single().Notice.Title, foyer.Pushes.Sent.Single().Notice.Body));
        Assert.Equal("Cover the tomatoes.", (string)(await api.ReadAsync("/potager/v1/jobs"))["frost"]!["detail"]!);
        Assert.Contains("MARK_FROST", (await api.ReadAsync("/potager/v1/beds/" + bed))["bed"]!.All("marks").Select(m => (string)m!));
        Assert.Equal(1, await ListedAsync(foyer, "frost"));

        // Out of the ground: there's nothing left to save.
        await api.AddAsync($"/potager/v1/plantings/{planting}:finish", new { finishedOn = Garden.Day(0), outcome = "OUTCOME_WELL" });
        Assert.Equal(0, await RunAsync<FrostNotices>(foyer));
        Assert.Equal(0, await ListedAsync(foyer, "frost"));
        Assert.DoesNotContain("MARK_FROST", (await api.ReadAsync("/potager/v1/beds/" + bed))["bed"]!.All("marks").Select(m => (string)m!));
    }

    [Fact]
    public async Task A_changed_forecast_takes_the_warning_back_and_an_old_one_says_nothing()
    {
        var (foyer, api) = await StartAsync(degrees: 1);
        await using var _ = foyer;
        using var __ = api;
        await ListenAsync(api, "potager.frost");
        await api.PlantingAsync("Tomatoes", await api.BedAsync(), 90, 10);
        await SqlAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now() - interval '7 hours', hours_at = now() - interval '7 hours'");
        Assert.Equal(0, await RunAsync<FrostNotices>(foyer));
        await SqlAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now(), hours_at = now()");
        Assert.Equal(1, await RunAsync<FrostNotices>(foyer));
        // Too old to say either way.
        await SqlAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now() - interval '7 hours', hours_at = now() - interval '7 hours'; UPDATE home.weather_hours SET temperature_c = 9");
        await RunAsync<FrostNotices>(foyer);
        Assert.Equal(1, await ListedAsync(foyer, "frost"));
        await SqlAsync(foyer, "UPDATE home.weather_place SET last_ok_at = now(), hours_at = now()");
        await RunAsync<FrostNotices>(foyer);
        Assert.Equal(0, await ListedAsync(foyer, "frost"));

        // Told again if it comes back, once. A little over the line isn't called off: forecasts waver.
        async Task<(int Sent, long Listed)> AtAsync(double degrees)
        {
            await SqlAsync(foyer, FormattableString.Invariant($"UPDATE home.weather_hours SET temperature_c = {degrees}"));
            return (await RunAsync<FrostNotices>(foyer), await ListedAsync(foyer, "frost"));
        }

        Assert.Equal((1, 1), await AtAsync(0));
        Assert.Equal((0, 1), await AtAsync(2.1));
        Assert.Equal((0, 1), await AtAsync(1));
        Assert.Equal((0, 0), await AtAsync(3));
        Assert.Equal((0, 0), await AtAsync(0));
    }

    [Fact]
    public async Task One_persons_call_offs_dont_silence_another_and_its_back_whatever_the_time()
    {
        var (foyer, api) = await StartAsync(degrees: 1);
        await using var _ = foyer;
        using var __ = api;
        using var other = await foyer.ApiAsync("child");
        await api.PlantingAsync("Tomatoes", await api.BedAsync(), 90, 10);
        await ListenAsync(api, "potager.frost", daysBefore: 1);
        await ListenAsync(other, "potager.frost");
        async Task<int> AtAsync(double degrees)
        {
            await SqlAsync(foyer, FormattableString.Invariant($"UPDATE home.weather_hours SET temperature_c = {degrees}"));
            return await RunAsync<FrostNotices>(foyer);
        }

        // One of tomorrow night, and the other of tonight.
        Assert.Equal(2, await AtAsync(1));
        Assert.Equal(0, await AtAsync(9));
        // Neither is due any more by the hour they chose.
        await PreferAsync(api, "potager.frost", 1, now: false);
        await PreferAsync(other, "potager.frost", 0, now: false);
        Assert.Equal(2, await AtAsync(0));
        Assert.Equal(0, await AtAsync(9));
        // A day on, tomorrow night is tonight, twice called off for the first, and the other hasn't heard of it.
        await SqlAsync(foyer, "DELETE FROM potager.frost_nights WHERE night = (now() AT TIME ZONE 'Australia/Brisbane')::date; UPDATE potager.frost_nights SET night = night - 1; DELETE FROM home.notifications_sent");
        await PreferAsync(api, "potager.frost", 0);
        await PreferAsync(other, "potager.frost", 0);
        Assert.Equal(1, await AtAsync(1));
    }

    [Fact]
    public async Task Where_no_months_have_been_read_it_says_whose_these_are()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -30.1, longitude = 150.0, town = "Mallee Hollow", climate = "CLIMATE_COOL_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        const string Ours = "We have no months for a cool temperate climate yet: these are for the subtropics";
        Assert.Contains(Ours, (string)(await api.ReadAsync(Guide))["says"]!, StringComparison.Ordinal);
        Assert.StartsWith(Ours, (string)(await api.ReadAsync(Months))["says"]!, StringComparison.Ordinal);
        using var robin = await foyer.SignInAsync("robin");
        var page = await robin.GetStringAsync("/potager/plants/months", Ct);
        Assert.Contains(Ours, page, StringComparison.Ordinal);
        Assert.DoesNotContain("has the right ones", page, StringComparison.Ordinal);
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = 40.1, longitude = -100.0, town = "Prairie Hollow", climate = "CLIMATE_WARM_TEMPERATE" }, Ct)).EnsureSuccessStatusCode();
        Assert.Contains("south of the equator", (string)(await api.ReadAsync(Guide))["says"]!, StringComparison.Ordinal);
        Assert.Empty((await api.ReadAsync(Months)).All("plants"));
    }

    [Fact, Setting("potager.planting_day")]
    public async Task What_can_go_in_is_told_on_the_homes_day_and_only_whats_new()
    {
        var (foyer, api) = await StartAsync();
        await using var _ = foyer;
        using var __ = api;
        await ListenAsync(api, "potager.plant");
        var month = Garden.Today.Month;
        async Task ToSowAsync(string name) => await api.AddAsync("/potager/v1/plants", new { name, chosen = true, start = "START_DIRECT", sowFrom = month, sowTo = month % 12 + 1 });
        await ToSowAsync("Rocket");
        async Task DayAsync(DayOfWeek day)
        {
            (await api.PutAsJsonAsync("/v1/settings/potager.planting_day", new { value = day.ToString() }, Ct)).EnsureSuccessStatusCode();
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }

        await DayAsync(Garden.Today.AddDays(1).DayOfWeek);
        Assert.Equal(0, await RunAsync<SowNotices>(foyer));
        await DayAsync(Garden.Today.DayOfWeek);
        Assert.Equal(1, await RunAsync<SowNotices>(foyer));
        Assert.Equal(0, await RunAsync<SowNotices>(foyer));
        Assert.Equal("Sow rocket", foyer.Pushes.Sent.Single().Notice.Title);
        // A week on, as far as Foyer remembers, only what's come up since.
        await ToSowAsync("Kale");
        await SqlAsync(foyer, "DELETE FROM home.notifications_sent");
        Assert.Equal(1, await RunAsync<SowNotices>(foyer));
        Assert.Equal("Sow kale", foyer.Pushes.Sent.Last().Notice.Title);
    }

    /// <summary>What someone has been told is kept by their sign-in, which goes with them when they're made one with another entry: they aren't told again, and it can still be taken back.</summary>
    [Fact]
    public async Task What_someone_was_told_goes_with_them_when_two_are_made_one()
    {
        var (foyer, api) = await StartAsync(degrees: 1);
        await using var _ = foyer;
        using var __ = api;
        using var kid = await foyer.ApiAsync("child");
        await api.PlantingAsync("Tomatoes", await api.BedAsync(), 90, 10);
        var month = Garden.Today.Month;
        await api.AddAsync("/potager/v1/plants", new { name = "Rocket", chosen = true, start = "START_DIRECT", sowFrom = month, sowTo = month % 12 + 1 });
        (await api.PutAsJsonAsync("/v1/settings/potager.planting_day", new { value = Garden.Today.DayOfWeek.ToString() }, Ct)).EnsureSuccessStatusCode();
        await ListenAsync(kid, "potager.frost");
        await PreferAsync(kid, "potager.plant", 0);
        // The other isn't told now, whatever time of day it is.
        foreach (var kind in new[] { "potager.frost", "potager.plant" }) await PreferAsync(api, kind, 0, now: false);
        Assert.Equal((1, 1), (await RunAsync<FrostNotices>(foyer), await RunAsync<SowNotices>(foyer)));

        async Task<List<JsonNode?>> PeopleAsync() => [.. (await api.ReadAsync("/v1/people")).All("people")];
        var other = (string)(await PeopleAsync()).Single(p => (bool?)p!["isMe"] != true)!["id"]!;
        var made = await api.PostAsJsonAsync("/v1/people", new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD" }, Ct);
        made.EnsureSuccessStatusCode();
        var keep = (string)(await PeopleAsync()).Single(p => (string?)p!["name"] == "Robin")!["id"]!;
        (await api.PostAsJsonAsync($"/v1/people/{keep}:merge", new { otherId = other }, Ct)).EnsureSuccessStatusCode();
        Assert.DoesNotContain(await PeopleAsync(), p => (string)p!["id"]! == other);

        // Only by what the garden remembers of it.
        await SqlAsync(foyer, "DELETE FROM home.notifications_sent");
        Assert.Equal((0, 0), (await RunAsync<FrostNotices>(foyer), await RunAsync<SowNotices>(foyer)));
        Assert.Equal(1, await ListedAsync(foyer, "frost"));
        await SqlAsync(foyer, "UPDATE home.weather_hours SET temperature_c = 9");
        Assert.Equal(0, await RunAsync<FrostNotices>(foyer));
        Assert.Equal(0, await ListedAsync(foyer, "frost"));
        // Theirs still, and nobody else's.
        await SqlAsync(foyer, "UPDATE home.weather_hours SET temperature_c = 1");
        Assert.Equal(1, await RunAsync<FrostNotices>(foyer));
    }

    /// <summary>One phone that's told of it at a time just gone by the clock at home.</summary>
    private static async Task ListenAsync(HttpClient api, string kind, int daysBefore = 0)
    {
        (await api.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://web.push.apple.com/" + Guid.NewGuid().ToString("N"), p256dh = Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)]), auth = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)) }, Ct)).EnsureSuccessStatusCode();
        await PreferAsync(api, kind, daysBefore);
    }

    private static async Task PreferAsync(HttpClient api, string kind, int daysBefore, bool now = true)
    {
        // Twelve hours off is hours away, or hours ago.
        var time = DateTime.UtcNow.AddHours(now ? 10 : 22).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        (await api.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind, enabled = true, lead = new { daysBefore, time } } } }, Ct)).EnsureSuccessStatusCode();
        // A choice is taken up within the second.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
    }

    private static async Task<int> RunAsync<T>(Arrangement foyer) where T : notnull
    {
        await using var scope = foyer.Of("potager").Services.CreateAsyncScope();
        var notices = scope.ServiceProvider.GetRequiredService<T>();
        return notices is FrostNotices frost ? await frost.RunOnceAsync(Ct) : await ((SowNotices)(object)notices).RunOnceAsync(Ct);
    }

    private static async Task SqlAsync(Arrangement foyer, string sql)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> ListedAsync(Arrangement foyer, string about)
    {
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand($"SELECT count(*) FROM home.notices WHERE about = '{about}'");
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task A_garden_in_use_keeps_its_months_and_a_renamed_plant_is_left_alone()
    {
        await using var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(await services.NewDatabaseAsync(), n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA home; CREATE TABLE home.people (id uuid PRIMARY KEY)", Ct);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261228070603_Families", Ct);
        await db.Database.ExecuteSqlRawAsync("UPDATE potager.plants SET name = 'Passionfruit', name_key = 'passionfruit' WHERE name_key = 'tomatoes'; UPDATE potager.plants SET sow_from = 10, sow_to = 3 WHERE name_key = 'beans'", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);
        var plants = await db.Plants.AsNoTracking().ToDictionaryAsync(p => p.NameKey, Ct);
        Assert.Equal((null, (short)0, null), (plants["passionfruit"].Key, plants["passionfruit"].Frost, plants["passionfruit"].MinSoilC));
        Assert.Equal(("beans", (short)10, (short)3, (short)1, (short)16), (plants["beans"].Key, plants["beans"].SowFrom!.Value, plants["beans"].SowTo!.Value, plants["beans"].Frost, plants["beans"].MinSoilC!.Value));
        Assert.Equal(21, plants.Values.Count(p => p.Key is not null));
        // Those nobody has changed are known for the subtropics', or their pages couldn't say whose months they are.
        Assert.Equal(["beans", "passionfruit"], plants.Values.Where(p => p.MonthsFor is null).Select(p => p.NameKey).Order());
        Assert.All(plants.Values, p => Assert.True(p.MonthsFor is null or 2));
        Assert.Equal((34, 22), (await db.PlantMonths.CountAsync(Ct), await db.PlantMonths.CountAsync(m => m.Climate == 3, Ct)));
    }
}
