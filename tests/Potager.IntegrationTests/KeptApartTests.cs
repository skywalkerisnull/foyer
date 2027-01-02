using System.Net.Http.Json;
using Foyer;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Potager.Data;
using Potager.Data.Migrations;

namespace Potager.IntegrationTests;

/// <summary>Step 6 of keeping homes apart (ADR-0028) on a garden in use: whose its rows are afterwards, and what two homes may each have.</summary>
public sealed class KeptApartTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid Another = Guid.Parse("0b000000-0000-7000-8000-000000000002");

    /// <summary>A made-up garden as the version before has it, with something in each table of a home's.</summary>
    private const string Rows = """
        INSERT INTO home.people (id, name, name_key, role, colour, subject, created_at, updated_at) SELECT md5('person' || i)::uuid, 'Person ' || i, 'person ' || i, 1, 1, 'sub-' || i, now(), now() FROM generate_series(1, 3) i;
        INSERT INTO potager.areas (id, name, name_key, width_cm, length_cm, north_deg, added_at, updated_at) SELECT md5('area' || i)::uuid, 'Area ' || i, 'area ' || i, 900, 600, 0, now(), now() FROM generate_series(1, 2) i;
        INSERT INTO potager.beds (id, name, name_key, kind, size, sun, note, added_on, updated_at, area_id, width_cm, length_cm, x_cm, y_cm, turn_deg, reservoir_litres, left_with)
          SELECT md5('bed' || i)::uuid, 'Bed ' || i, 'bed ' || i, 1, '', 1, 'Made up', DATE '2026-06-01', now(), md5('area' || 1 + i % 2)::uuid, 100, 200, 10 * i % 500, 0, 0, CASE WHEN i % 2 = 0 THEN 60 END, CASE WHEN i % 7 = 0 THEN md5('move')::uuid END FROM generate_series(1, 12) i;
        INSERT INTO potager.supports (id, name, kind, bed_id, side, height_cm, blocks_sun, note, added_at, updated_at) SELECT md5('support' || i)::uuid, '', 1, md5('bed' || i)::uuid, 1, 180, true, '', now(), now() FROM generate_series(1, 12, 3) i;
        INSERT INTO potager.grounds (id, kind, name, name_key, area_id, x1_cm, y1_cm, x2_cm, y2_cm, round, note, updated_at) SELECT md5('ground' || i)::uuid, 1, 'Lawn ' || i, 'lawn ' || i, md5('area1')::uuid, 0, 0, 100, 100, false, '', now() FROM generate_series(1, 12, 2) i;
        INSERT INTO potager.seed_packets (id, plant_id, variety, origin, supplier, amount_left, kept_in, note, added_by, updated_at) SELECT md5('packet' || i)::uuid, p.id, 'Kind ' || i, 1, '', 2, '', '', md5('person' || 1 + i % 3)::uuid, now() FROM generate_series(1, 12) i JOIN (SELECT id, row_number() OVER (ORDER BY id) n FROM potager.plants) p ON p.n = 1 + i % 22;
        INSERT INTO potager.plantings (id, plant_id, bed_id, started_on, start, ready_on, finished_on, outcome, note, updated_at, packet_id, support_id)
          SELECT md5('planting' || i)::uuid, p.id, md5('bed' || 1 + i % 12)::uuid, DATE '2026-06-01' + i % 200, 1, DATE '2026-09-01' + i % 200, CASE WHEN i % 3 = 0 THEN DATE '2026-10-01' + i % 90 END, 0, '', now(), md5('packet' || 1 + i % 12)::uuid, CASE WHEN i % 5 = 0 THEN md5('support1')::uuid END
          FROM generate_series(1, 4 * 12) i JOIN (SELECT id, row_number() OVER (ORDER BY id) n FROM potager.plants) p ON p.n = 1 + i % 22;
        INSERT INTO potager.planting_moves (id, planting_id, from_bed_id, to_bed_id, moved_at, arrived_on, left_on) SELECT md5('went' || i)::uuid, md5('planting' || i)::uuid, md5('bed1')::uuid, md5('bed2')::uuid, now(), DATE '2026-06-01', DATE '2026-07-01' FROM generate_series(1, 12) i;
        INSERT INTO potager.harvests (id, plant_id, planting_id, tree_id, picked_on, amount, unit, note, picked_by, pantry_wanted, recorded_at)
          SELECT md5('picked' || i)::uuid, p.plant_id, p.id, CASE WHEN i % 9 = 0 THEN md5('bed1')::uuid END, DATE '2026-09-01' + i % 120, 1.5, 1, '', md5('person' || 1 + i % 3)::uuid, false, now() FROM generate_series(1, 8 * 12) i JOIN potager.plantings p ON p.id = md5('planting' || 1 + i % (4 * 12))::uuid;
        INSERT INTO potager.fills (id, bed_id, filled_at, found, only_looked, factor_before, factor_after, filled_by) SELECT md5('fill' || i)::uuid, md5('bed' || 1 + i % 12)::uuid, now() - i * interval '7 hours', 2, false, 1.2, 1.2, md5('person1')::uuid FROM generate_series(1, 8 * 12) i;
        INSERT INTO potager.fill_notices (fill_id, subject, empty) SELECT md5('fill' || i)::uuid, 'sub-' || 1 + i % 4, false FROM generate_series(1, 12) i;
        INSERT INTO potager.sow_notices (plant_id, subject, from_on, last_weeks) SELECT id, 'sub-' || i, DATE '2026-09-01', false FROM potager.plants, generate_series(1, 4) i;
        INSERT INTO potager.frost_nights (night, subject, called_off, again) SELECT DATE '2026-07-01' + n, 'sub-' || i, n = 1, false FROM generate_series(1, 2) n, generate_series(1, 4) i;
        INSERT INTO potager.job_ticks (kind, about, done_on, done_by) SELECT 1, md5('bed' || 1 + i % 12)::uuid, DATE '2026-06-01' + i / 12, md5('person1')::uuid FROM generate_series(1, 16 * 12) i;
        INSERT INTO potager.map_moves (id, bed_id, moved_by, moved_at, added, shape, from_revision, made_revision, area_id) SELECT md5('shift' || i)::uuid, md5('bed' || i)::uuid, md5('person1')::uuid, now(), false, 1, now(), now(), md5('area1')::uuid FROM generate_series(1, 12) i;
        INSERT INTO potager.spray_products (id, name, name_key, used_for, bee_warning, note, updated_at, put_away) SELECT md5('product' || i)::uuid, 'Product ' || i, 'product ' || i, '', false, '', now(), i = 3 FROM generate_series(1, 3) i;
        INSERT INTO potager.sprays (id, product_id, sprayed_at, note, sprayed_by, recorded_at) SELECT md5('spray' || i)::uuid, md5('product' || 1 + i % 3)::uuid, now() - i * interval '1 day', '', md5('person2')::uuid, now() FROM generate_series(1, 12) i;
        INSERT INTO potager.spray_beds (spray_id, bed_id) SELECT md5('spray' || i)::uuid, md5('bed' || i)::uuid FROM generate_series(1, 12) i;
        INSERT INTO potager.spray_grounds (spray_id, ground_id) SELECT md5('spray' || i)::uuid, md5('ground1')::uuid FROM generate_series(1, 12) i;
        INSERT INTO potager.spray_plantings (spray_id, planting_id) SELECT md5('spray' || i)::uuid, md5('planting' || i)::uuid FROM generate_series(1, 12) i;
        INSERT INTO potager.spray_waits (id, product_id, subject, until) SELECT md5('wait' || i)::uuid, CASE WHEN i > 2 THEN md5('product1')::uuid END, 'sub-' || 1 + i % 2, now() + interval '3 days' FROM generate_series(1, 4) i;
        INSERT INTO potager.chores (id, kind, name, ground_id, every_count, every_unit, months, started_on, wants, person_id, steps, tools, note, makes_waste, product, water_in, spray_product_id, booked_who, booked_phone, booked_note, updated_at)
          SELECT md5('chore' || i)::uuid, 1, 'Mow ' || i, md5('ground' || i)::uuid, 2, 2, 0, DATE '2026-06-01', 0, md5('person1')::uuid, '{{}}', '', '', true, '', false, md5('product1')::uuid, '', '', '', now() FROM generate_series(1, 12, 2) i;
        INSERT INTO potager.chore_records (id, chore_id, ground_id, kind, title, done_on, counts_from, skipped, person_id, who, recorded_by, note, product, amount, water_in, spray_id, recorded_at)
          SELECT md5('did' || i)::uuid, md5('chore1')::uuid, md5('ground1')::uuid, 1, 'Mow', DATE '2026-06-01' + i, DATE '2026-06-01' + i, false, md5('person1')::uuid, '', md5('person2')::uuid, '', '', '', false, CASE WHEN i % 4 = 0 THEN md5('spray1')::uuid END, now() FROM generate_series(1, 12) i;
        INSERT INTO potager.moved (move_id, at) VALUES (md5('move')::uuid, now());
        INSERT INTO potager.moving_answers (move_id, thing_id, way) SELECT md5('move')::uuid, md5('bed' || i)::uuid, 1 FROM generate_series(1, 12) i;
        INSERT INTO potager.beds_before_move (move_id, bed_id, water_factor, made_revision) SELECT md5('move')::uuid, md5('bed' || i)::uuid, 1.2, now() FROM generate_series(1, 12) i;
        INSERT INTO potager.plantings_before_move (move_id, planting_id, bed_id) SELECT md5('move')::uuid, md5('planting' || i)::uuid, md5('bed1')::uuid FROM generate_series(1, 12) i;
        INSERT INTO potager.months_before_move (move_id, plant_id, source, note, made_revision) SELECT md5('move')::uuid, id, '', '', now() FROM potager.plants;
        """;

    /// <summary>Every column, key and index of the garden's, in PostgreSQL's own words.</summary>
    private const string Shape = """
        SELECT string_agg(x, E'\n' ORDER BY x) AS "Value" FROM (
          SELECT format('%s.%s %s %s', c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull) x FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid WHERE c.relnamespace = 'potager'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
          UNION ALL SELECT format('%s %s %s', conrelid::regclass, conname, pg_get_constraintdef(oid)) FROM pg_constraint WHERE connamespace = 'potager'::regnamespace
          UNION ALL SELECT indexdef FROM pg_indexes WHERE schemaname = 'potager') e
        """;

    private static async Task<string> AskAsync(PotagerDbContext db, string sql) => await db.Database.SqlQueryRaw<string>(sql).SingleAsync(Ct);

    /// <summary>All there is in each table, but for the home.</summary>
    private static async Task<Dictionary<string, string>> RowsAsync(PotagerDbContext db)
    {
        var all = new Dictionary<string, string>();
        foreach (var table in _20270102055327_KeptApart.Tables) all[table] = await AskAsync(db, $"SELECT count(*) || ' ' || md5(string_agg(r, '' ORDER BY r)) AS \"Value\" FROM (SELECT (to_jsonb(t) - 'household_id')::text r FROM potager.{table} t) x");
        return all;
    }

    private static string Migration(PotagerDbContext db, string name) => db.Database.GetMigrations().Single(m => m.EndsWith("_" + name, StringComparison.Ordinal));

    [Fact]
    public async Task Every_row_of_a_garden_in_use_is_the_one_homes_and_stays_as_it_was_there_and_back()
    {
        await using var db = Garden.TablesOn(await services.WithAHomeAsync());
        var home = await db.HomeThereAsync();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Migration(db, "LeftWithAHome"), Ct);
        await db.Database.ExecuteSqlRawAsync(Rows, Ct);
        var (rows, shape) = (await RowsAsync(db), await AskAsync(db, Shape));
        Assert.DoesNotContain(rows, r => r.Value.StartsWith("0 ", StringComparison.Ordinal) || r.Value.Length == 0);

        await migrator.MigrateAsync(Migration(db, "KeptApartIndexed"), Ct);
        Assert.Equal(rows, await RowsAsync(db));
        foreach (var table in _20270102055327_KeptApart.Tables) Assert.Equal((table, "0"), (table, await AskAsync(db, $"SELECT count(*)::text AS \"Value\" FROM potager.{table} WHERE household_id <> '{home}'")));

        // The version before goes on, knowing nothing of homes: what it adds is the one home's, and what it may not add it still may not.
        const string Shed = "INSERT INTO potager.beds (id, name, name_key, kind, size, sun, note, added_on, updated_at) VALUES (md5('shed')::uuid, 'Shed', 'shed', 1, '', 0, '', DATE '2026-12-01', now())";
        await db.Database.ExecuteSqlRawAsync(Shed, Ct);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlRawAsync(Shed.Replace("md5('shed')", "md5('other')", StringComparison.Ordinal), Ct));
        using (CurrentHome.Be(home)) Assert.Equal("Shed", (await db.Beds.SingleAsync(b => b.NameKey == "shed", Ct)).Name);
        using (CurrentHome.Be(Another)) Assert.Empty(await db.Beds.ToListAsync(Ct));
        await db.Database.ExecuteSqlRawAsync("DELETE FROM potager.beds WHERE name_key = 'shed'", Ct);

        // Back, and forward again.
        await migrator.MigrateAsync(Migration(db, "LeftWithAHome"), Ct);
        Assert.Equal(shape, await AskAsync(db, Shape));
        Assert.Equal(rows, await RowsAsync(db));
        await migrator.MigrateAsync(Migration(db, "KeptApartIndexed"), Ct);
        Assert.Equal(rows, await RowsAsync(db));

        // The people beside the sign-ins (6b), there and back.
        shape = await AskAsync(db, Shape);
        await migrator.MigrateAsync(Migration(db, "ByPerson"), Ct);
        Assert.Equal("0", await AskAsync(db, "SELECT count(*)::text AS \"Value\" FROM potager.fill_notices WHERE person_id IS NOT NULL OR subject = ''"));
        await migrator.MigrateAsync(Migration(db, "KeptApartIndexed"), Ct);
        Assert.Equal(shape, await AskAsync(db, Shape));
        Assert.Equal(rows, await RowsAsync(db));
    }

    /// <summary>A phone names what it adds. A name that's another home's can't be saved twice while ids are one key for all, so it's refused, at once and with nothing of theirs.</summary>
    [Fact]
    public async Task An_id_that_is_another_homes_is_refused_and_says_nothing()
    {
        await using var foyer = await Garden.StartAsync(services, split: false, ["potager"]);
        using var api = await foyer.ApiAsync("parent");
        var packet = (string)(await api.AddAsync("/potager/v1/seed-packets:add", new { packets = new[] { new { plantName = "Okra", note = "Theirsonly" } } })).All("packets")[0]!["id"]!;
        var chore = (string)(await api.AddAsync("/potager/v1/chores", new { kind = "CHORE_KIND_OWN", name = "Theirsonly", when = new { whenWanted = true } }))["id"]!;
        await using (var db = Garden.TablesOn(foyer.Database))
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO home.households (id, name, created_at) VALUES ({Another}, 'Another', now())", Ct);
            await db.Database.ExecuteSqlAsync($"WITH p AS (UPDATE potager.plants SET household_id = {Another} WHERE name_key = 'okra') UPDATE potager.seed_packets SET household_id = {Another}", Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE potager.chores SET household_id = {Another}", Ct);
        }

        foreach (var (path, body, field) in new (string, object, string)[]
        {
            ("/potager/v1/seed-packets:add", new { packets = new[] { new { id = packet, plantName = "Beans" } } }, "packets"),
            ("/potager/v1/chores", new { id = chore, kind = "CHORE_KIND_OWN", name = "Sweep", when = new { whenWanted = true } }, "id"),
        })
        {
            using var answer = await api.PostAsJsonAsync(path, body, Ct).WaitAsync(TimeSpan.FromSeconds(20), Ct);
            Assert.DoesNotContain("Theirsonly", await answer.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            Assert.Equal([field], await answer.RefusedAsync());
        }
    }

    /// <summary>Keys that are names or days are one for each home, once the old ones have gone (step 14). The plants to begin with are each home's own, with ids of their own; the months for each climate are the same for all.</summary>
    [Fact]
    public async Task Two_homes_may_each_have_the_same_names_nights_and_plants()
    {
        var database = await services.WithAHomeAsync();
        Guid first;
        await using (var db = Garden.TablesOn(database))
        {
            await db.Database.MigrateAsync(Ct);
            first = await db.HomeThereAsync();
            var old = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
            old.DropOldKeys(PotagerDbContext.Schema, _20270102055327_KeptApart.Tables);
            foreach (var step in old.Operations.Cast<SqlOperation>()) await db.Database.ExecuteSqlRawAsync(step.Sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), Ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO home.households (id, name, created_at) VALUES ({Another}, 'Another', now())", Ct);
        }

        List<PlantEntity> begins;
        await using (var db = Garden.TablesOn(database)) using (CurrentHome.Be(first)) begins = await db.Plants.AsNoTracking().ToListAsync(Ct);
        Assert.Equal(22, begins.Count);
        await using (var db = Garden.TablesOn(database))
        using (CurrentHome.Be(Another))
        {
            Assert.Empty(await db.Plants.ToListAsync(Ct));
            // As it would be given them on the day it begins.
            foreach (var plant in begins) plant.Id = Guid.CreateVersion7();
            db.AddRange(begins);
            await db.SaveChangesAsync(Ct);
        }

        foreach (var (home, note) in new[] { (first, "ours"), (Another, "theirs") })
        {
            using var its = CurrentHome.Be(home);
            await using var db = Garden.TablesOn(database);
            db.Add(new BedEntity { Id = Guid.CreateVersion7(), Name = "Back fence", NameKey = "back fence", Kind = 1, Note = note, AddedOn = new(2026, 12, 1), UpdatedAt = DateTimeOffset.UtcNow });
            db.Add(new SprayProductEntity { Id = Guid.CreateVersion7(), Name = "Soap", NameKey = "soap", Note = note, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
            // Twice, as the round does: changed where it's there, in this home alone.
            foreach (var off in new[] { true, home == first })
                await db.UpsertAsync(new FrostNightEntity { Night = new(2026, 7, 1), Subject = "sam", CalledOff = off }, Ct, change: n => new { n.CalledOff });
            await db.Plants.Where(p => p.Key == "beans").ExecuteUpdateAsync(s => s.SetProperty(p => p.Note, note), Ct);
        }

        foreach (var (home, note) in new[] { (first, "ours"), (Another, "theirs") })
        {
            using var its = CurrentHome.Be(home);
            await using var db = Garden.TablesOn(database);
            Assert.Equal((note, note, note), ((await db.Beds.SingleAsync(Ct)).Note, (await db.SprayProducts.SingleAsync(Ct)).Note, (await db.Plants.SingleAsync(p => p.Key == "beans", Ct)).Note));
            Assert.Equal(home == first, (await db.FrostNights.SingleAsync(Ct)).CalledOff);
            Assert.Equal((22, 34, 22), (await db.Plants.CountAsync(Ct), await db.PlantMonths.CountAsync(Ct), await db.PlantFigures.CountAsync(Ct)));
        }
    }
}
