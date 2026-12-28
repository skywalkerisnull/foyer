using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Potager.Data;

namespace Potager.IntegrationTests;

/// <summary>The seed bank's tables, put under a garden that's already in use.</summary>
public sealed class SeedMigrationTests(Services services)
{
    private static readonly Guid Beans = new("018f0000-0000-7000-8000-000000000002"), Tomatoes = new("018f0000-0000-7000-8000-000000000021");

    [Fact]
    public async Task A_garden_in_use_keeps_what_it_has_and_a_renamed_plant_gets_no_seed_years()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new PotagerDbContext(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql(await services.NewDatabaseAsync(), n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options);
        // All that the garden's own tables need of the home's.
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA home; CREATE TABLE home.people (id uuid PRIMARY KEY)", ct);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261227105346_Garden", ct);

        // The family's tomatoes are now something else, their beans are only noted on, and they've a plant of their own.
        var (bed, own) = (Guid.NewGuid(), Guid.NewGuid());
        await db.Database.ExecuteSqlAsync($"UPDATE potager.plants SET name = 'Passionfruit', name_key = 'passionfruit' WHERE id = {Tomatoes}", ct);
        await db.Database.ExecuteSqlAsync($"UPDATE potager.plants SET note = 'By the tank', chosen = true WHERE id = {Beans}", ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO potager.plants (id, name, name_key, chosen, start, note, source, updated_at) VALUES ({own}, 'Tomatoes', 'tomatoes', false, 0, '', '', now())", ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO potager.beds (id, name, name_key, kind, size, sun, note, added_on, updated_at) VALUES ({bed}, 'Back fence', 'back fence', 1, '', 0, '', DATE '2026-12-01', now())", ct);
        foreach (var (plant, finished, outcome) in new[] { (Beans, (DateOnly?)null, 0), (Tomatoes, new DateOnly(2026, 12, 20), 1) })
            await db.Database.ExecuteSqlAsync($"INSERT INTO potager.plantings (id, plant_id, bed_id, started_on, start, finished_on, outcome, note, updated_at) VALUES ({Guid.NewGuid()}, {plant}, {bed}, DATE '2026-12-02', 1, {finished}, {(short)outcome}, 'North end', now())", ct);

        await migrator.MigrateAsync("20261228024646_Seeds", ct);

        async Task<int?> YearsAsync(Guid plant) => (await db.Database.SqlQuery<int?>($"SELECT seed_keeps_years::int AS \"Value\" FROM potager.plants WHERE id = {plant}").ToListAsync(ct)).Single();
        Assert.Equal((3, null, null), (await YearsAsync(Beans), await YearsAsync(Tomatoes), await YearsAsync(own)));
        Assert.Equal(["Beans|By the tank", "Passionfruit|"], await db.Database.SqlQuery<string>($"SELECT name || '|' || note AS \"Value\" FROM potager.plants WHERE id IN ({Beans}, {Tomatoes})").OrderBy(n => n).ToListAsync(ct));
        // Every planting's there as it was, from no packet.
        Assert.Equal(2, await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM potager.plantings WHERE note = 'North end' AND bed_id = {bed} AND packet_id IS NULL AND variety = '' AND came_up = 0 AND seeds_used IS NULL").SingleAsync(ct));

        // And whatever has been added since goes on top.
        await migrator.MigrateAsync(cancellationToken: ct);
        Assert.Equal(2, await db.Plantings.CountAsync(ct));
    }
}
