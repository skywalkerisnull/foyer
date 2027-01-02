using Foyer;
using Foyer.Host.Data;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Tablinum.Data;
using Tablinum.Data.Migrations;

namespace Tablinum.IntegrationTests;

/// <summary>Step 6 of keeping homes apart (ADR-0028) on a house in use: whose its rows are afterwards, and what two homes may each have.</summary>
public sealed class KeptApartTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid Another = Guid.Parse("0b000000-0000-7000-8000-000000000002");

    /// <summary>A made-up house as the version before has it, with something in each table.</summary>
    private const string Rows = """
        INSERT INTO home.people (id, name, name_key, role, colour, subject, created_at, updated_at) SELECT md5('person' || i)::uuid, 'Person ' || i, 'person ' || i, 1, 1, 'sub-' || i, now(), now() FROM generate_series(1, 3) i;
        INSERT INTO tablinum.things (id, name, place, kind, make, model, serial, bought_from, notes, created_at, updated_at, revision, left_with) SELECT md5('thing' || i)::uuid, 'Thing ' || i, 'Laundry', 1, '', '', '', '', '', now(), now(), 1, CASE WHEN i = 7 THEN md5('move')::uuid END FROM generate_series(1, 12) i;
        INSERT INTO tablinum.consumables (id, name, size, name_key, remaining, note, revision) SELECT md5('consumable' || i)::uuid, 'Filter ' || i, '', 'filter ' || i || E'\n', 3, '', 1 FROM generate_series(1, 4) i;
        INSERT INTO tablinum.rooms (id, thing_id, name, note, battery_id, battery_count, position, revision) SELECT md5('room' || i)::uuid, md5('thing1')::uuid, 'Room ' || i, '', CASE WHEN i > 1 THEN md5('consumable1')::uuid END, 1, i, 1 FROM generate_series(1, 4) i;
        INSERT INTO tablinum.trades (id, name, does, phone, note, revision) SELECT md5('trade' || i)::uuid, 'Trade ' || i, 'Plumbing', '', '', 1 FROM generate_series(1, 2) i;
        INSERT INTO tablinum.jobs (id, thing_id, name, every_months, once, steps, minutes, tools, manual_page, person_id, next_due, room_id, created_at, updated_at, revision, round)
          SELECT md5('job' || i)::uuid, CASE WHEN i > 2 THEN md5('thing' || i)::uuid END, 'Job ' || i, CASE WHEN i % 3 > 0 THEN 6 END, i % 3 = 0, '{}', 10, '', 0, CASE WHEN i % 2 = 0 THEN md5('person1')::uuid END, DATE '2026-12-01' + i, CASE WHEN i = 4 THEN md5('room1')::uuid END, now(), now(), 1, 1 FROM generate_series(1, 12) i;
        INSERT INTO tablinum.job_uses (job_id, consumable_id, amount) SELECT md5('job' || i)::uuid, md5('consumable1')::uuid, 1 FROM generate_series(1, 6) i;
        INSERT INTO tablinum.job_things (job_id, thing_id) SELECT md5('job' || i)::uuid, md5('thing2')::uuid FROM generate_series(1, 6) i;
        INSERT INTO tablinum.work (id, thing_id, job_id, what, done_on, person_id, person_name, trade_id, trade_name, note, cost_cents, recorded_by, recorded_at)
          SELECT md5('work' || i)::uuid, md5('thing' || i)::uuid, CASE WHEN i % 2 = 0 THEN md5('job' || i)::uuid END, 'Cleaned', DATE '2026-11-01' + i, md5('person1')::uuid, 'Person 1', CASE WHEN i % 4 = 0 THEN md5('trade1')::uuid END, '', '', 0, md5('person2')::uuid, now() FROM generate_series(1, 12) i;
        INSERT INTO tablinum.work_uses (work_id, consumable_id, amount) SELECT md5('work' || i)::uuid, md5('consumable1')::uuid, 1 FROM generate_series(1, 6) i;
        INSERT INTO tablinum.bookings (id, job_id, work_id, "on", trade_id, note, cost_cents) SELECT md5('booking' || i)::uuid, md5('job' || i)::uuid, CASE WHEN i = 2 THEN md5('work2')::uuid END, DATE '2026-12-05', md5('trade1')::uuid, '', 0 FROM generate_series(1, 3) i;
        INSERT INTO tablinum.papers (id, thing_id, kind, name, content_type, size_bytes, added_at, work_id) SELECT md5('paper' || i)::uuid, md5('thing' || i)::uuid, 1, 'Manual', 'application/pdf', 4, now(), CASE WHEN i = 1 THEN md5('work1')::uuid END FROM generate_series(1, 4) i;
        INSERT INTO tablinum.paper_files (paper_id, content) SELECT id, '\x25504446'::bytea FROM tablinum.papers;
        INSERT INTO tablinum.purchases (id, consumable_id, amount, at) SELECT md5('bought' || i)::uuid, md5('consumable' || i)::uuid, 2, now() FROM generate_series(1, 4) i;
        INSERT INTO tablinum.room_checks (id, job_id, room_id, work_id, result, note, made_job_id) SELECT md5('check' || i)::uuid, md5('job1')::uuid, md5('room' || i)::uuid, CASE WHEN i = 1 THEN md5('work1')::uuid END, 1, '', CASE WHEN i = 2 THEN md5('job3')::uuid END FROM generate_series(1, 4) i;
        INSERT INTO tablinum.battery_changes (id, room_id, "on", work_id, check_id, consumable_id, took, recorded_at) SELECT md5('battery' || i)::uuid, md5('room' || i)::uuid, DATE '2026-11-01', md5('work1')::uuid, md5('check' || i)::uuid, md5('consumable1')::uuid, 1, now() FROM generate_series(1, 4) i;
        INSERT INTO tablinum.bins (id, name, holds, lid, body, count, yes, no, garden_waste, only_if_full, every_weeks, known, on_day, weekdays, dates, created_at, revision) SELECT md5('bin' || i)::uuid, 'Bin ' || i, '', '#d5224f', '#333333', 1, '{}', '{}', false, false, 1, DATE '2026-12-01', NULL, '{}', '{}', now(), 1 FROM generate_series(1, 3) i;
        INSERT INTO tablinum.bin_changes (bin_id, planned, day) SELECT md5('bin' || i)::uuid, DATE '2026-12-08', DATE '2026-12-09' FROM generate_series(1, 3) i;
        INSERT INTO tablinum.bin_holidays (day) VALUES ('2026-12-25'), ('2027-01-01');
        INSERT INTO tablinum.bin_turns (place, person_id, since) SELECT i, md5('person' || 1 + i)::uuid, DATE '2026-11-30' FROM generate_series(0, 2) i;
        INSERT INTO tablinum.bins_out (day, out_by, in_at, in_by) SELECT DATE '2026-12-01' + 7 * i, md5('person1')::uuid, now(), md5('person2')::uuid FROM generate_series(0, 2) i;
        INSERT INTO tablinum.moved (move_id, at) VALUES (md5('move')::uuid, now());
        INSERT INTO tablinum.moving_answers (move_id, thing_id, way) SELECT md5('move')::uuid, md5('thing' || i)::uuid, 1 FROM generate_series(1, 12) i;
        INSERT INTO tablinum.rounds_before_move (move_id, job_id, thing_id) SELECT md5('move')::uuid, md5('job' || i)::uuid, md5('thing1')::uuid FROM generate_series(1, 6) i;
        """;

    /// <summary>Every column, key and index of the house's, in PostgreSQL's own words.</summary>
    private const string Shape = """
        SELECT string_agg(x, E'\n' ORDER BY x) AS "Value" FROM (
          SELECT format('%s.%s %s %s', c.relname, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull) x FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid WHERE c.relnamespace = 'tablinum'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
          UNION ALL SELECT format('%s %s %s', conrelid::regclass, conname, pg_get_constraintdef(oid)) FROM pg_constraint WHERE connamespace = 'tablinum'::regnamespace
          UNION ALL SELECT indexdef FROM pg_indexes WHERE schemaname = 'tablinum') e
        """;

    /// <summary>A database with Foyer's own tables in it and a home, and none of the house's yet.</summary>
    private async Task<(string Database, Guid Home)> WithAHomeAsync()
    {
        var database = await services.NewDatabaseAsync();
        await using var home = new HomeDbContext(new DbContextOptionsBuilder<HomeDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", HomeDbContext.Schema)).Options);
        await home.Database.MigrateAsync(Ct);
        return (database, await home.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM home.households").SingleAsync(Ct));
    }

    private static TablinumDbContext TablesOn(string database) => new(new DbContextOptionsBuilder<TablinumDbContext>().UseNpgsql(database, n => n.MigrationsHistoryTable("__migrations", TablinumModule.Id)).Options);

    private static async Task<string> AskAsync(TablinumDbContext db, string sql) => await db.Database.SqlQueryRaw<string>(sql).SingleAsync(Ct);

    /// <summary>All there is in each table, but for the home.</summary>
    private static async Task<Dictionary<string, string>> RowsAsync(TablinumDbContext db)
    {
        var all = new Dictionary<string, string>();
        foreach (var table in _20270102061440_KeptApart.Tables) all[table] = await AskAsync(db, $"SELECT count(*) || ' ' || md5(string_agg(r, '' ORDER BY r)) AS \"Value\" FROM (SELECT (to_jsonb(t) - 'household_id')::text r FROM tablinum.{table} t) x");
        return all;
    }

    private static string Migration(TablinumDbContext db, string name) => db.Database.GetMigrations().Single(m => m.EndsWith("_" + name, StringComparison.Ordinal));

    [Fact]
    public async Task Every_row_of_a_house_in_use_is_the_one_homes_and_stays_as_it_was_there_and_back()
    {
        var (database, home) = await WithAHomeAsync();
        await using var db = TablesOn(database);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Migration(db, "LeftWithAHome"), Ct);
        await db.Database.ExecuteSqlRawAsync(Rows.Replace("{}", "{{}}", StringComparison.Ordinal), Ct);
        var (rows, shape) = (await RowsAsync(db), await AskAsync(db, Shape));
        Assert.DoesNotContain(rows, r => r.Value is null || r.Value.StartsWith("0 ", StringComparison.Ordinal));

        await migrator.MigrateAsync(Migration(db, "KeptApartIndexed"), Ct);
        Assert.Equal(rows, await RowsAsync(db));
        foreach (var table in _20270102061440_KeptApart.Tables) Assert.Equal((table, "0"), (table, await AskAsync(db, $"SELECT count(*)::text AS \"Value\" FROM tablinum.{table} WHERE household_id <> '{home}'")));

        // The version before goes on, knowing nothing of homes: what it adds is the one home's, and what it may not add it still may not.
        const string Filter = "INSERT INTO tablinum.consumables (id, name, size, name_key, remaining, note, revision) VALUES (md5('new')::uuid, 'Bulb', '', 'bulb', 1, '', 1)";
        await db.Database.ExecuteSqlRawAsync(Filter, Ct);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlRawAsync(Filter.Replace("md5('new')", "md5('other')", StringComparison.Ordinal), Ct));
        using (CurrentHome.Be(home)) Assert.Equal("Bulb", (await db.Consumables.SingleAsync(c => c.NameKey == "bulb", Ct)).Name);
        using (CurrentHome.Be(Another)) Assert.Empty(await db.Consumables.ToListAsync(Ct));
        await db.Database.ExecuteSqlRawAsync("DELETE FROM tablinum.consumables WHERE name_key = 'bulb'", Ct);

        // Back, and forward again.
        await migrator.MigrateAsync(Migration(db, "LeftWithAHome"), Ct);
        Assert.Equal(shape, await AskAsync(db, Shape));
        Assert.Equal(rows, await RowsAsync(db));
        await migrator.MigrateAsync(Migration(db, "KeptApartIndexed"), Ct);
        Assert.Equal(rows, await RowsAsync(db));
    }

    /// <summary>Keys that are names, days or places in a turn are one for each home, once the old ones have gone (step 14). A house begins with nothing, so a later home needs no first rows.</summary>
    [Fact]
    public async Task Two_homes_may_each_have_the_same_names_days_and_turns()
    {
        var (database, first) = await WithAHomeAsync();
        await using (var db = TablesOn(database))
        {
            await db.Database.MigrateAsync(Ct);
            Assert.All(await RowsAsync(db), r => Assert.Null(r.Value));
            var old = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
            old.DropOldKeys(TablinumModule.Id, _20270102061440_KeptApart.Tables);
            foreach (var step in old.Operations.Cast<SqlOperation>()) await db.Database.ExecuteSqlRawAsync(step.Sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), Ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO home.households (id, name, created_at) VALUES ({Another}, 'Another', now())", Ct);
            await db.Database.ExecuteSqlAsync($"INSERT INTO home.people (id, household_id, name, name_key, role, colour, created_at, updated_at) VALUES ({first}, {first}, 'Sam', 'sam', 1, 1, now(), now()), ({Another}, {Another}, 'Alex', 'alex', 1, 1, now(), now())", Ct);
        }

        // Somebody of each, by the home's own id.
        var (day, later) = (new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 14));
        foreach (var home in new[] { first, Another })
        {
            using var its = CurrentHome.Be(home);
            await using var db = TablesOn(database);
            db.Add(new ConsumableEntity { Id = Guid.CreateVersion7(), Name = "Filter", NameKey = "filter\n", Note = home.ToString() });
            db.Add(new BinHolidayEntity { Day = day });
            db.Add(new BinTurnEntity { Place = 0, PersonId = home, Since = day });
            await db.SaveChangesAsync(Ct);
            // Twice, as two phones do: kept where it's there, in this home alone.
            for (var i = 0; i < 2; i++) await db.InsertMissingAsync(new BinsOutEntity { Day = home == first ? day : later, OutBy = home }, Ct);
        }

        foreach (var home in new[] { first, Another })
        {
            using var its = CurrentHome.Be(home);
            await using var db = TablesOn(database);
            Assert.Equal((home.ToString(), home, home), ((await db.Consumables.SingleAsync(Ct)).Note, (await db.BinTurns.SingleAsync(Ct)).PersonId, (await db.Set<BinsOutEntity>().SingleAsync(Ct)).OutBy!.Value));
            Assert.Equal(1, await db.Set<BinHolidayEntity>().CountAsync(Ct));
        }
    }

    /// <summary>A phone names what it adds. A name that's another home's can't be saved twice while ids are one key for all, so it's refused, with nothing of theirs.</summary>
    [Fact]
    public async Task An_id_that_is_another_homes_is_refused_and_says_nothing()
    {
        await using var foyer = await House.StartAsync(services, split: false);
        using var adult = await foyer.ApiAsync("parent");
        object Bin(string id, string name) => new { id, name, lid = "#d5224f", count = 1, holds = "", schedule = new { every = new { weeks = 1, known = House.In(1), day = "BIN_WEEKDAY_" + House.Today.AddDays(1).DayOfWeek.ToString().ToUpperInvariant() } } };
        object Work(string id, string what) => new { id, what, place = "Shed", doneOn = House.In(0) };
        var (bin, work) = (Guid.CreateVersion7().ToString(), Guid.CreateVersion7().ToString());
        await adult.PostItAsync("bins", Bin(bin, "Theirsonly"));
        await adult.PostItAsync("work", Work(work, "Theirsonly"));
        await using (var db = TablesOn(foyer.Database))
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO home.households (id, name, created_at) VALUES ({Another}, 'Another', now())", Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE tablinum.bins SET household_id = {Another}", Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE tablinum.work SET household_id = {Another}, recorded_by = NULL", Ct);
        }

        foreach (var refused in new[] { await adult.PostItAsync("bins", Bin(bin, "Red"), 400), await adult.PostItAsync("work", Work(work, "New tap"), 400) })
        {
            Assert.DoesNotContain("Theirsonly", refused.ToString(), StringComparison.Ordinal);
            Assert.Equal("That isn't an id of its own.", refused.Wrong("id"));
        }
    }
}
