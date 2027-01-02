using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>What a deploy finds: a home and a garden from before the map, the seeds, the weather and the boxes, with a season in them.</summary>
public sealed class GardenInUseTests(Services services)
{
    private static readonly Guid Beans = new("018f0000-0000-7000-8000-000000000002"), Tomatoes = new("018f0000-0000-7000-8000-000000000021");
    public static TheoryData<bool> Both => [false, true];

    [Theory, MemberData(nameof(Both))]
    public async Task A_garden_in_use_comes_through_whole_and_goes_on(bool split)
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await services.NewDatabaseAsync();
        async Task ToAsync(DbContext db, string migration) => await db.GetService<IMigrator>().MigrateAsync(migration, ct);
        await using (var home = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options)) await ToAsync(home, "20261228055404_Notices");
        var (fence, pot, lemon, growing, gone, harvest, sam) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options))
        {
            await ToAsync(db, "20261227105346_Garden");
            await db.Database.ExecuteSqlAsync($"INSERT INTO home.people (id, name, name_key, role, colour, created_at, updated_at) VALUES ({sam}, 'Sam', 'sam', 1, 1, now(), now())", ct);
            foreach (var (id, name, kind, water) in ((Guid, string, int, short?)[])[(fence, "Back fence", 1, 2), (pot, "Herb pot", 2, 1), (lemon, "Lemon", 3, null)])
                await db.Database.ExecuteSqlAsync($"INSERT INTO potager.beds (id, name, name_key, kind, size, sun, note, water_every_days, added_on, updated_at) VALUES ({id}, {name}, {name.ToLowerInvariant()}, {(short)kind}, '2 x 1 m', 1, 'Compost in May', {water}, {Garden.Today.AddDays(-200)}, now())", ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.plantings (id, plant_id, bed_id, started_on, start, ready_on, outcome, note, updated_at) VALUES ({growing}, {Beans}, {fence}, {Garden.Today.AddDays(-60)}, 1, {Garden.Today}, 0, 'North end', now())", ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.plantings (id, plant_id, bed_id, started_on, start, finished_on, outcome, note, updated_at) VALUES ({gone}, {Tomatoes}, {fence}, {Garden.Today.AddDays(-190)}, 1, {Garden.Today.AddDays(-80)}, 1, '', now())", ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.harvests (id, plant_id, planting_id, picked_on, amount, unit, note, picked_by, pantry_wanted, recorded_at) VALUES ({harvest}, {Tomatoes}, {gone}, {Garden.Today.AddDays(-90)}, 2.5, 1, '', {sam}, false, now())", ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.job_ticks (kind, about, done_on, done_by) VALUES (1, {fence}, {Garden.Today.AddDays(-1)}, {sam})", ct);
        }

        await using var foyer = await Arrangement.StartOnAsync(database, services, split, ["mise", "potager"], () => [new Mise.Server.MiseModule(), new PotagerModule()], Arrangement.NoRounds);
        // Sam won't be signing in, so whoever does isn't asked first whether they're Sam.
        await using (var data = Npgsql.NpgsqlDataSource.Create(database))
        await using (var never = data.CreateCommand("UPDATE home.people SET never_signs_in = true WHERE name = 'Sam'")) Assert.Equal(1, await never.ExecuteNonQueryAsync(ct));
        using var api = await foyer.ApiAsync("parent");
        async Task<JsonNode> BedAsync(Guid id) => (await api.ReadAsync("/potager/v1/beds")).All("beds").Single(b => (string)b!["id"]! == id.ToString())!;
        // As they were, on no map, and none of them a wicking box.
        Assert.Equal(3, (await api.ReadAsync("/potager/v1/beds")).All("beds").Count);
        var bed = await BedAsync(fence);
        Assert.Equal(("Back fence", "2 x 1 m", "Compost in May", 2), ((string)bed["name"]!, (string)bed["size"]!, (string)bed["note"]!, (int)bed["waterEveryDays"]!));
        Assert.Equal(0, (int?)bed["reservoirLitres"] ?? 0);
        var beans = (await api.ReadAsync("/potager/v1/plantings")).All("plantings").Single(p => (string)p!["id"]! == growing.ToString())!;
        Assert.Equal(("Back fence", "North end"), ((string)beans["bedName"]!, (string)beans["note"]!));
        var was = Assert.Single((await api.ReadAsync("/potager/v1/harvests?on=" + Garden.Day(-90))).All("harvests"))!;
        Assert.Equal((2.5, "Sam"), ((double)was["amount"]!, (string)was["pickedBy"]!));
        // Watered yesterday, every two days; the pot has nothing in it.
        Assert.Equal(["JOB_KIND_HARVEST"], (await api.ReadAsync("/potager/v1/jobs")).All("jobs").Where(j => (string)j!["kind"]! != "JOB_KIND_SOW").Select(j => (string)j!["kind"]!));

        using var alex = await foyer.SignInAsync("alex");
        foreach (var path in (string[])["garden", "garden/setup", "jobs", "seeds", "plants", "harvests", "beds/" + fence, "beds/" + pot, "beds/" + lemon, "plantings/" + growing, "plantings/" + gone])
            Assert.Equal((path, HttpStatusCode.OK), (path, (await alex.GetAsync("/potager/" + path, ct)).StatusCode));

        // And it goes on: a box now, with the season it has had.
        bed["reservoirLitres"] = 100;
        (bed["widthCm"], bed["lengthCm"]) = (100, 200);
        using var saved = await api.PutAsJsonAsync("/potager/v1/beds/" + fence, bed, ct);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(ct));
        await api.AddAsync($"/potager/v1/beds/{fence}:fill", new { });
        Assert.Equal(1.2, (double)(await api.ReadAsync("/potager/v1/boxes")).All("boxes").Single()!["factor"]!);
    }
}
