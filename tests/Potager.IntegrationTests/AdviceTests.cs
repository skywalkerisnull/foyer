using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Potager.Data;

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

    [Fact]
    public async Task A_garden_in_use_keeps_its_months_and_a_renamed_plant_is_left_alone()
    {
        await using var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(await services.NewDatabaseAsync(), n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA home; CREATE TABLE home.people (id uuid PRIMARY KEY)", Ct);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261228070603_Families", Ct);
        await db.Database.ExecuteSqlRawAsync("UPDATE potager.plants SET name = 'Passionfruit', name_key = 'passionfruit' WHERE name_key = 'tomatoes'; UPDATE potager.plants SET sow_from = 10 WHERE name_key = 'beans'", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);
        var plants = await db.Plants.AsNoTracking().ToDictionaryAsync(p => p.NameKey, Ct);
        Assert.Equal((null, (short)0, null), (plants["passionfruit"].Key, plants["passionfruit"].Frost, plants["passionfruit"].MinSoilC));
        Assert.Equal(("beans", (short)10, (short)3, (short)1, (short)16), (plants["beans"].Key, plants["beans"].SowFrom!.Value, plants["beans"].SowTo!.Value, plants["beans"].Frost, plants["beans"].MinSoilC!.Value));
        Assert.Equal(21, plants.Values.Count(p => p.Key is not null));
        // What a plant came with is what's kept for the subtropics, or its page couldn't say whose months they are.
        var months = await db.PlantMonths.AsNoTracking().ToListAsync(Ct);
        Assert.Equal((22, 22), (months.Count(m => m.Climate == 2), months.Count(m => m.Climate == 3)));
        Assert.All(plants.Values.Where(p => p.Key is not null and not "beans"), p => Assert.Contains(months, m => m.PlantKey == p.Key && m.Climate == 2 && m.SowFrom == p.SowFrom && m.SowTo == p.SowTo && p.Note.Contains(m.Note, StringComparison.Ordinal)));
    }
}
