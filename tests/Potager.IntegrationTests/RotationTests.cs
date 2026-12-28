using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>What was where, and what's best not there again. The beds are invented.</summary>
public sealed class RotationTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    /// <summary>Something that went in and came out, this many days ago.</summary>
    private static async Task GrewAsync(HttpClient api, string bed, string plant, int from, int to, object? area = null)
    {
        var it = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync(plant), bedId = bed, startedOn = Garden.Day(-from), area });
        await api.AddAsync($"/potager/v1/plantings/{it["id"]}:finish", new { outcome = "OUTCOME_WELL", finishedOn = Garden.Day(-to) });
    }

    private static async Task<string[]> InAsync(HttpClient api, string on) =>
        [.. (await api.ReadAsync("/potager/v1/garden?on=" + on)).All("beds").SelectMany(b => b!.All("growing").Select(g => $"{b!["name"]}: {g!["plantName"]}, {g["familyName"]}"))];

    [Fact]
    public async Task A_warning_never_stops_a_planting()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var bed = await api.BedAsync();
        await GrewAsync(api, bed, "Tomatoes", 300, 100);
        await GrewAsync(api, bed, "Lettuce", 300, 100);

        var after = await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Capsicums"), bedId = bed });
        var says = Assert.Single(after.All("warnings").Select(w => (string)w!));
        Assert.StartsWith("Tomato family was here until ", says, StringComparison.Ordinal);
        Assert.Equal(says, Assert.Single((await api.ReadAsync("/potager/v1/plantings?growing=true")).All("plantings").Single()!.All("warnings").Select(w => (string)w!)));
        Assert.Contains(says, WebUtility.HtmlDecode(await alex.GetStringAsync("/potager/plantings/" + after["id"], Ct)), StringComparison.Ordinal);
        Assert.Empty((await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Lettuce"), bedId = bed })).All("warnings"));

        // The bed says what's waiting, a pot has nothing to say, and the form has it apart.
        var waiting = Assert.Single((await api.ReadAsync("/potager/v1/beds/" + bed)).All("families"))!;
        Assert.Equal(("FAMILY_TOMATO", "Tomatoes", Garden.Day(-100)), ((string)waiting["family"]!, (string)waiting["plantName"]!, (string)waiting["lastOn"]!));
        Assert.Contains("Give these a rest here", await alex.GetStringAsync("/potager/beds/" + bed, Ct), StringComparison.Ordinal);
        var form = await alex.GetStringAsync("/potager/plantings/new?bed=" + bed, Ct);
        Assert.Matches("Best not in Back fence yet[^~]*Potatoes, tomato family was in Back fence until", form);
        Assert.Contains(">Lettuce<", form, StringComparison.Ordinal);
        var pot = await api.BedAsync(also: new { name = "Pot", kind = "BED_KIND_POT" });
        await GrewAsync(api, pot, "Tomatoes", 300, 100);
        Assert.Empty((await api.ReadAsync("/potager/v1/beds/" + pot)).All("families"));
        Assert.Empty((await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Tomatoes"), bedId = pot })).All("warnings"));
        Assert.DoesNotContain("Best not in", await alex.GetStringAsync("/potager/plantings/new?bed=" + pot, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_garden_on_a_winters_day_shows_what_was_in_then()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var bed = await api.BedAsync();
        await GrewAsync(api, bed, "Broccoli", 200, 100);
        await api.AddAsync("/potager/v1/plantings", new { plantId = await api.PlantAsync("Beans"), bedId = bed, startedOn = Garden.Day(-90) });

        Assert.Equal(["Back fence: Broccoli, Cabbage family"], await InAsync(api, Garden.Day(-150)));
        Assert.Empty(await InAsync(api, Garden.Day(-201)));
        // The day it was finished it had gone, and the day something went in it's there.
        Assert.Empty(await InAsync(api, Garden.Day(-100)));
        Assert.Equal(["Back fence: Beans, Pea family"], await InAsync(api, Garden.Day(-90)));
        Assert.Equal(["Broccoli"], (await api.ReadAsync("/potager/v1/plantings?on=" + Garden.Day(-150))).All("plantings").Select(p => (string)p!["plantName"]!));

        // Today is today, and there's nothing to say of tomorrow.
        Assert.Equal("", (string?)(await api.ReadAsync("/potager/v1/garden?on=" + Garden.Day(0)))["on"] ?? "");
        foreach (var path in (string[])["garden", "plantings"]) Assert.Equal(["on"], await (await api.GetAsync($"/potager/v1/{path}?on={Garden.Day(1)}", Ct)).RefusedAsync());

        // Its page is to be looked at, and nothing else.
        var page = await alex.GetStringAsync("/potager/garden?on=" + Garden.Day(-150), Ct);
        Assert.Contains("Back to today", page, StringComparison.Ordinal);
        Assert.Contains("Broccoli", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Beans", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/plantings/new", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/potager/garden/edit", page, StringComparison.Ordinal);
        foreach (var odd in (string[])["tuesday", Garden.Day(1), "0001-01-01"]) Assert.DoesNotContain("Back to today", await alex.GetStringAsync("/potager/garden?on=" + odd, Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_earlier_day_stays_in_the_area_thats_showing()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var (yard, patio) = (await api.AreaAsync("Back yard"), await api.AreaAsync("Patio"));
        foreach (var (name, area, plant) in ((string, string, string)[])[("Box 1", yard, "Broccoli"), ("Box 2", patio, "Beans")])
        {
            var bed = await api.BedAsync(name);
            await api.AddAsync($"/potager/v1/beds/{bed}:place", new { widthCm = 100, lengthCm = 100, placement = new { areaId = area, xCm = 200, yCm = 200 } });
            await GrewAsync(api, bed, plant, 200, 100);
        }

        Assert.Equal(["Box 1: Broccoli, Cabbage family", "Box 2: Beans, Pea family"], await InAsync(api, Garden.Day(-150)));
        var page = await alex.GetStringAsync($"/potager/garden/{patio}?on={Garden.Day(-150)}", Ct);
        Assert.Contains("Beans", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Broccoli", page, StringComparison.Ordinal);
        Assert.Contains($"href=\"/potager/garden/{patio}\">Back to today", page, StringComparison.Ordinal);
        Assert.Contains($"/potager/garden/{yard}?on={Garden.Day(-150)}", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_removed_beds_plantings_arent_on_the_old_map()
    {
        await using var foyer = await Garden.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        var (kept, gone) = (await api.BedAsync(), await api.BedAsync("Old box"));
        await GrewAsync(api, kept, "Broccoli", 200, 100);
        await GrewAsync(api, gone, "Beans", 200, 100);
        (await api.DeleteAsync("/potager/v1/beds/" + gone, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["Back fence: Broccoli, Cabbage family"], await InAsync(api, Garden.Day(-150)));
    }

    [Fact]
    public async Task A_family_is_the_familys_to_say_and_a_renamed_plant_isnt_given_one()
    {
        await using (var foyer = await Garden.StartAsync(services, false))
        {
            using var api = await foyer.ApiAsync("parent");
            var added = await api.AddAsync("/potager/v1/plants", new { name = "Eggplant", family = "FAMILY_TOMATO" });
            Assert.Equal("FAMILY_TOMATO", (string)added["family"]!);
            Assert.Equal(["family"], await (await api.PostAsJsonAsync("/potager/v1/plants", new { name = "Odd", family = 40 }, Ct)).RefusedAsync());
            Assert.Equal(22, (await api.ReadAsync("/potager/v1/plants")).All("plants").Count(p => (string)p!["name"]! != "Eggplant" && (string?)p["family"] is { } f && f != "FAMILY_UNSPECIFIED"));
        }

        await using var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(await services.NewDatabaseAsync(), n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA home; CREATE TABLE home.people (id uuid PRIMARY KEY)", Ct);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261228070403_Wicking", Ct);
        await db.Database.ExecuteSqlRawAsync("UPDATE potager.plants SET name = 'Passionfruit', name_key = 'passionfruit' WHERE name_key = 'tomatoes'", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);
        Assert.Equal(["Capsicums 1", "Passionfruit 0"], await db.Plants.Where(p => p.NameKey == "passionfruit" || p.NameKey == "capsicums").OrderBy(p => p.Name).Select(p => p.Name + " " + p.Family).ToListAsync(Ct));
    }
}
