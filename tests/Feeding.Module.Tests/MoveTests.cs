using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>Feeding's tables are its own schema of Foyer's one database.</summary>
public class MoveTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string[]> ReadAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var all = new List<string>();
        while (await reader.ReadAsync(Ct)) all.Add(reader.GetValue(0).ToString()!);
        return [.. all];
    }

    private static Task<string[]> TablesAsync(string database, string schema) => ReadAsync(database, $"SELECT tablename FROM pg_tables WHERE schemaname = '{schema}'");

    [Theory, InlineData(false), InlineData(true)]
    public async Task On_an_empty_database_it_makes_its_own_tables_in_its_own_schema(bool split)
    {
        await using var app = await FeedingApp.StartAsync(containers, await containers.EmptyDatabaseAsync(), split);
        Assert.Contains("FeedingEntries", await TablesAsync(app.Database, "feeding"));
        Assert.Empty(await TablesAsync(app.Database, "public"));
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(5), Ebm = true, EbmMl = 90 });
        Assert.Equal(["1"], await ReadAsync(app.Database, "SELECT count(*) FROM feeding.\"FeedingEntries\""));
    }

    [Fact]
    public async Task What_todays_app_kept_is_there_once_its_moved()
    {
        var database = await containers.EmptyDatabaseAsync();
        // As today's app makes them, and with what it would have in them.
        await using (var old = new FeedingContext(new DbContextOptionsBuilder<FeedingContext>().UseNpgsql(database).Options))
        {
            await old.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(BeforeHomes, Ct);
            await old.Database.ExecuteSqlRawAsync("""
                INSERT INTO "FeedingEntries" ("BabyId", "DateTime", "IsBF", "IsEBM", "IsIF", "AmountEBM", "VitaminDAdministered", "CreatedAt", "IsDeleted") VALUES (1, now() - interval '2 hours', false, true, false, '110', false, now(), false)
                """, Ct);
            await old.Database.ExecuteSqlRawAsync("""INSERT INTO "DataProtectionKeys" ("FriendlyName", "Xml") VALUES ('k', '<key/>')""", Ct);
        }

        var history = await ReadAsync(database, "SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\" ORDER BY 1");
        await ReadAsync(database, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "to-its-own-schema.sql"), Ct));

        await using var app = await FeedingApp.StartAsync(containers, database);
        Assert.Empty(await TablesAsync(database, "public"));
        Assert.Equal(["0"], await ReadAsync(database, "SELECT count(*) FROM feeding.\"DataProtectionKeys\""));
        Assert.Equal(history, (await ReadAsync(database, "SELECT \"MigrationId\" FROM feeding.\"__EFMigrationsHistory\" ORDER BY 1")).Take(history.Length));
        using var api = await app.ApiAsync();
        Assert.Equal(110, Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds")).Feeds).EbmMl);
        // Its ids go on from where they were.
        await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(5), Ebm = true, EbmMl = 90 });
        Assert.Equal(["1", "2"], await ReadAsync(database, "SELECT \"Id\" FROM feeding.\"FeedingEntries\" ORDER BY 1"));
    }

    /// <summary>Today's app hasn't the last few migrations, so they're applied to its records here, as Foyer starts.</summary>
    [Fact]
    public async Task What_an_older_version_kept_is_brought_up_to_date_as_it_starts()
    {
        var database = await containers.EmptyDatabaseAsync();
        await using (var old = new FeedingContext(new DbContextOptionsBuilder<FeedingContext>().UseNpgsql(database).Options))
        {
            await old.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20260526120612_AddPersistenceTables", Ct);
            await old.Database.ExecuteSqlRawAsync("""
                INSERT INTO "SleepSessions" ("StartTime", "EndTime", "DurationMinutes", "CreatedAt", "IsDeleted") VALUES (now() - interval '3 hours', now() - interval '2 hours', 60, now(), false);
                INSERT INTO "Measurements" ("DateTime", "MeasurementType", "WeightMeasurement_WeightGrams", "WeightMeasurement_IsClothed", "WeightMeasurement_ScaleType", "CreatedAt", "IsDeleted")
                VALUES (now() - interval '2 hours', 'Weight', 7800, false, 'DigitalBaby', now(), false), (now() - interval '3 hours', 'Weight', 7700, false, 'MechanicalBaby', now(), false);
                INSERT INTO "Medicines" ("Name", "IntervalHours", "IsActive", "SortOrder", "CreatedAt", "IsDeleted") VALUES ('Panadol', 4, true, 1, now(), false);
                INSERT INTO "MedicationDoses" ("MedicineId", "AdministeredAt", "CreatedAt", "IsDeleted") SELECT "Id", now() - interval '1 hour', now(), false FROM "Medicines" WHERE "Name" = 'Panadol';
                """, Ct);
        }

        await ReadAsync(database, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "to-its-own-schema.sql"), Ct));
        await using var app = await FeedingApp.StartAsync(containers, database);
        Assert.Contains("20261228071118_AddHowMeasuredSaid", await ReadAsync(database, "SELECT \"MigrationId\" FROM feeding.\"__EFMigrationsHistory\""));
        using var api = await app.ApiAsync();
        Assert.Equal(60, Assert.Single((await api.GetAsync<ListSleepsResponse>("sleeps")).Sleeps).Minutes);
        // What it wrote for a weight is there as it was. The kind of scales it always says isn't taken for an answer, and another is.
        Assert.Equal([(7.8, ScaleKind.Unspecified), (7.7, ScaleKind.MechanicalBaby)], (await api.GetAsync<ListMeasurementsResponse>("measurements")).Measurements.Select(m => (m.WeightKg, m.Scale)));
        Assert.Equal(["DigitalBaby", "MechanicalBaby"], await ReadAsync(database, "SELECT \"WeightMeasurement_ScaleType\" FROM feeding.\"Measurements\" WHERE \"HowSaid\" IS NULL ORDER BY \"Id\""));
        Assert.Equal(MedicineState.Waiting, (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines.Single(m => m.Name == "Panadol").Status.State);
        // And what those migrations are for works.
        var sent = new Feed { Breast = true, ClientId = Rest.NewId() };
        Assert.Equal((await api.PostAsync<Feed>("feeds", sent)).Id, (await api.PostAsync<Feed>("feeds", sent)).Id);
    }

    private static FeedingContext Open(string database) => new(new DbContextOptionsBuilder<FeedingContext>().UseNpgsql(database).Options);

    /// <summary>Those since know where Foyer has the tables, and Foyer's own beside them: they come once these have been moved.</summary>
    internal const string BeforeHomes = "20270102080620_MedicineMadeOnce";
    private static Task UpToHomesAsync(FeedingContext db) => db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(BeforeHomes, Ct);

    private const string BeforeBabies = "20261228071118_AddHowMeasuredSaid";
    private static readonly string[] Theirs = ["ChartInsights", "ChatConversations", "Events", "FeedingEntries", "FoodPlans", "FoodReactions", "MealLogs", "Measurements", "MedicationDoses", "SleepSessions", "SolidFoodLogs"];

    /// <summary>In the shape today's app has, with invented rows in every table there is, half of them deleted. The profile is as given, or there's none.</summary>
    private async Task<string> InTheOldShapeAsync(string? profile, string at = BeforeBabies)
    {
        var database = await containers.EmptyDatabaseAsync();
        await using var old = Open(database);
        await old.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(at, Ct);
        await using var data = NpgsqlDataSource.Create(database);
        await using (var fill = data.CreateCommand(InventedRows)) await fill.ExecuteNonQueryAsync(Ct);
        await using var keep = data.CreateCommand("""INSERT INTO "AppSettings" ("Key", "Value", "CreatedAt", "UpdatedAt") SELECT k, v, '2026-06-01Z', '2026-07-01Z' FROM (VALUES ('BabyProfile', $1), ('FormulaSettings', '{"UseCustomFeedingSchedule":true,"FeedsPerDay":6,"AdjustmentPercentage":10}')) s(k, v) WHERE v IS NOT NULL""");
        keep.Parameters.Add(new() { Value = (object?)profile ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        await keep.ExecuteNonQueryAsync(Ct);
        return database;
    }

    /// <summary>Two invented rows in each of Feeding's tables that hasn't any, wherever it is, and the second is deleted.</summary>
    internal const string InventedRows = """
            DO $$
            DECLARE t record; done text[] := '{}'; names text; vals text; n int;
            BEGIN
                -- Those that lead to nothing first, then those that lead only to them.
                WHILE EXISTS (SELECT 1 FROM pg_tables WHERE schemaname = 'public' AND tablename <> '__EFMigrationsHistory' AND tablename <> ALL (done)) LOOP
                    FOR t IN SELECT c.oid, c.relname FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND c.relname <> '__EFMigrationsHistory' AND c.relname <> ALL (done)
                        AND NOT EXISTS (SELECT 1 FROM pg_constraint f JOIN pg_class r ON r.oid = f.confrelid WHERE f.conrelid = c.oid AND f.contype = 'f' AND r.relname <> ALL (done)) LOOP
                        FOR n IN 1..2 LOOP
                            SELECT string_agg(quote_ident(a.attname), ','), string_agg(CASE
                                WHEN a.attname = 'IsDeleted' THEN CASE n WHEN 2 THEN 'true' ELSE 'false' END
                                WHEN format_type(a.atttypid, NULL) = 'boolean' THEN 'false'
                                WHEN format_type(a.atttypid, NULL) IN ('integer', 'bigint', 'numeric', 'double precision', 'real') THEN n::text
                                WHEN format_type(a.atttypid, NULL) LIKE 'timestamp%' OR format_type(a.atttypid, NULL) = 'date' THEN 'now()'
                                WHEN format_type(a.atttypid, NULL) = 'interval' THEN quote_literal('1 hour')
                                WHEN format_type(a.atttypid, NULL) = 'uuid' THEN 'gen_random_uuid()'
                                ELSE quote_literal('invented' || n) END, ',')
                            INTO names, vals FROM pg_attribute a WHERE a.attrelid = t.oid AND a.attnum > 0 AND NOT a.attisdropped AND a.attidentity = '' AND a.attgenerated = '' AND a.attnotnull;
                            EXECUTE format('INSERT INTO public.%I (%s) VALUES (%s)', t.relname, names, vals);
                        END LOOP;
                        done := done || t.relname::text;
                    END LOOP;
                END LOOP;
            END $$;
            """;

    private static async Task<string[]> CountsAsync(string database, string schema)
    {
        var counts = new List<string>();
        foreach (var table in (await TablesAsync(database, schema)).Order(StringComparer.Ordinal).Where(t => t is not ("__EFMigrationsHistory" or "Babies" or "DataProtectionKeys" or "DistributedCache" or "HeldFiles" or "RecordsVersions")))
            counts.Add($"{table} {(await ReadAsync(database, $"SELECT count(*) FROM {schema}.\"{table}\""))[0]}");
        return [.. counts];
    }

    /// <summary>As scripts/bring-to-foyer.sh brings them at the switch: the old shape, moved by the SQL, and brought up to date as Foyer starts.</summary>
    [Theory, InlineData(BeforeBabies), InlineData("20260526120612_AddPersistenceTables")]
    public async Task Every_record_is_the_only_childs_afterwards_and_none_is_lost(string at)
    {
        var database = await InTheOldShapeAsync("""{"Name":"Invented","Initial":"I","DateOfBirth":"2026-03-04","BirthWeightGrams":3420.5,"BirthHeightCm":51.25,"Sex":"female","Notes":"Eczema"}""", at);
        var before = await CountsAsync(database, "public");
        Assert.All(before, c => Assert.True(int.Parse(c.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture) >= 2, c));
        Assert.Superset(Theirs.ToHashSet(), before.Select(c => c.Split(' ')[0]).ToHashSet());
        await ReadAsync(database, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "to-its-own-schema.sql"), Ct));
        await using var app = await FeedingApp.StartAsync(containers, database);
        Assert.Equal(before, (await CountsAsync(database, "feeding")).Where(c => !c.StartsWith("MedicinesForBabies ", StringComparison.Ordinal)));
        // The child's details and how formula is worked out were two settings, and are the child's own. What they were stays, and nothing reads it.
        Assert.Equal(["BabyProfile", "FormulaSettings"], await ReadAsync(database, """SELECT "Key" FROM feeding."AppSettings" WHERE "Key" ~ '^(BabyProfile|FormulaSettings|Medicines)' ORDER BY 1"""));
        foreach (var table in Theirs)
        {
            Assert.Equal([before.Single(c => c.StartsWith(table + " ", StringComparison.Ordinal)).Split(' ')[1]], await ReadAsync(database, $"SELECT count(*) FROM feeding.\"{table}\" WHERE \"BabyId\" = (SELECT \"Id\" FROM feeding.\"Babies\")"));
            if (table != "ChartInsights") Assert.Equal(["1"], await ReadAsync(database, $"SELECT count(*) FROM feeding.\"{table}\" WHERE \"IsDeleted\""));
        }

        // Every medicine is that child's to be given or not, as it was the household's: the deleted one too.
        Assert.Equal(["1|1|false|false", "1|2|false|true"], await ReadAsync(database, HadBy.Replace("FROM ", "FROM feeding.", StringComparison.Ordinal).Replace("JOIN ", "JOIN feeding.", StringComparison.Ordinal)));

        // One that doesn't say whose it is can't be kept, and a child with records can't be taken out from under them.
        Assert.Equal([.. Theirs.Append("MedicinesForBabies").Order(StringComparer.Ordinal)], (await ReadAsync(database, "SELECT table_name FROM information_schema.columns WHERE table_schema = 'feeding' AND column_name = 'BabyId' AND is_nullable = 'NO' AND column_default IS NULL")).Order(StringComparer.Ordinal));
        Assert.Equal([.. Theirs.Append("MedicinesForBabies").Order(StringComparer.Ordinal)], (await ReadAsync(database, "SELECT DISTINCT r.relname FROM pg_constraint c JOIN pg_class r ON r.oid = c.conrelid WHERE c.contype = 'f' AND c.confrelid = 'feeding.\"Babies\"'::regclass AND c.confdeltype = 'r'")).Order(StringComparer.Ordinal));
        using var api = await app.ApiAsync();
        var baby = await api.GetAsync<Baby>("baby");
        Assert.Equal(("Invented", "2026-03-04", 3.4205, 51.25, BabySex.Female, "Eczema", false), (baby.Name, baby.BirthDate, baby.BirthWeightKg, baby.BirthLengthCm, baby.Sex, baby.Notes, baby.DetailsLost));
        Assert.Equal(6, (await api.GetAsync<FormulaGuide>("formula-guide")).Settings.FeedsPerDay);
    }

    private const string TheChild = """SELECT concat_ws('|', "Name", coalesce("BirthDate"::text, ''), "Sex", (SELECT count(*) FROM "FeedingEntries" WHERE "BabyId" = b."Id"), (SELECT count(*) FROM "AppSettings" WHERE "Key" = 'BabyProfile.lost')) FROM "Babies" b""";

    [Theory, InlineData(null), InlineData(""), InlineData("  \n"), InlineData("null"), InlineData("{}")]
    public async Task With_no_profile_theres_a_child_without_details(string? profile)
    {
        var database = await InTheOldShapeAsync(profile);
        await using (var db = Open(database)) await UpToHomesAsync(db);
        Assert.Equal(["||unspecified|2|0"], await ReadAsync(database, TheChild));
    }

    [Theory]
    [InlineData("""{"Name":"Invented","DateOfBirth":"2026-0"""), InlineData("""{"Name":"Invented","DateOfBirth":"2026-02-31"}"""), InlineData("""{"Name":"Invented","DateOfBirth":"4/3/2026"}"""), InlineData("""{"Name":5}"""), InlineData("""{"name":"Invented","dateOfBirth":"2026-03-04"}"""), InlineData("[1]"), InlineData("nonsense")]
    public async Task A_profile_that_cant_be_read_is_kept_as_it_was_beside_a_child_without_details(string profile)
    {
        var database = await InTheOldShapeAsync(profile);
        string[] made = ["AppSettings ", "MedicinesForBabies "];
        var before = (await CountsAsync(database, "public")).Where(c => !made.Any(m => c.StartsWith(m, StringComparison.Ordinal)));
        await using (var db = Open(database)) await UpToHomesAsync(db);
        Assert.Equal(before, (await CountsAsync(database, "public")).Where(c => !made.Any(m => c.StartsWith(m, StringComparison.Ordinal))));
        Assert.Equal([profile, profile], await ReadAsync(database, """SELECT "Value" FROM "AppSettings" WHERE "Key" IN ('BabyProfile', 'BabyProfile.lost')"""));
        Assert.Equal(["||unspecified|2|1"], await ReadAsync(database, TheChild));
        Assert.Equal(["true"], await ReadAsync(database, """SELECT ("FormulaSettings" IS NOT NULL)::text FROM "Babies" """));
    }

    [Fact]
    public async Task Its_said_until_the_details_are_typed_in_again()
    {
        const string Broken = """{"Name":"Invented","DateOfBirth":"2026-0""", Says = "couldn't be brought";
        var database = await InTheOldShapeAsync(Broken);
        await ReadAsync(database, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "to-its-own-schema.sql"), Ct));
        await using var app = await FeedingApp.StartAsync(containers, database);
        using var api = await app.ApiAsync();
        using var browser = await app.SignInAsync("robin");
        Assert.Contains(Says, await HomeAsync(), StringComparison.Ordinal);
        var baby = await api.GetAsync<Baby>("baby");
        Assert.True(baby.DetailsLost);
        // Each start warns of it, and never says what's in it.
        var heard = new Heard(app.Services);
        await new FeedingModule().MigrateAsync(heard, Ct);
        Assert.Contains("couldn't be read", Assert.Single(heard.Said), StringComparison.Ordinal);
        Assert.DoesNotContain("Invented", heard.Said[0], StringComparison.Ordinal);
        // A name alone isn't what's missing.
        baby.Name = "Invented";
        baby = await api.PutAsync<Baby>("baby", baby);
        Assert.True(baby.DetailsLost);
        baby.BirthDate = DateTime.UtcNow.AddDays(-90).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.False((await api.PutAsync<Baby>("baby", baby)).DetailsLost);
        Assert.DoesNotContain(Says, await HomeAsync(), StringComparison.Ordinal);
        Assert.Equal([Broken], await ReadAsync(database, """SELECT "Value" FROM feeding."AppSettings" WHERE "Key" = 'BabyProfile.unread'"""));

        async Task<string> HomeAsync() => System.Net.WebUtility.HtmlDecode(await browser.GetStringAsync("/", Ct));
    }

    [Fact]
    public async Task If_one_record_cant_be_given_to_the_child_nothing_is_changed()
    {
        var database = await InTheOldShapeAsync("""{"Name":"Invented"}""");
        // The last but one of them.
        await ReadAsync(database, """
            CREATE FUNCTION no() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'no'; END $$;
            CREATE TRIGGER no BEFORE UPDATE ON "ChatConversations" FOR EACH ROW EXECUTE FUNCTION no();
            """);
        var before = await CountsAsync(database, "public");
        await using (var db = Open(database)) await Assert.ThrowsAsync<PostgresException>(() => UpToHomesAsync(db));
        Assert.Equal(before, await CountsAsync(database, "public"));
        Assert.DoesNotContain("Babies", await TablesAsync(database, "public"));
        Assert.Equal(["0"], await ReadAsync(database, "SELECT count(*) FROM information_schema.columns WHERE column_name = 'BabyId'"));
        Assert.Equal(["1"], await ReadAsync(database, """SELECT count(*) FROM "AppSettings" WHERE "Key" = 'BabyProfile'"""));
        Assert.Equal([BeforeBabies], await ReadAsync(database, """SELECT max("MigrationId") FROM "__EFMigrationsHistory" """));
    }

    private const string HadBy = """SELECT concat_ws('|', f."BabyId", f."MedicineId", f."Given"::text, m."IsDeleted"::text) FROM "MedicinesForBabies" f JOIN "Medicines" m ON m."Id" = f."MedicineId" ORDER BY f."BabyId", f."MedicineId" """;

    /// <summary>What was the household's to stop becomes each child's, and nothing looks different: every child there is goes on with what there was.</summary>
    [Fact]
    public async Task Every_child_there_is_has_every_medicine_there_was_as_it_was()
    {
        var database = await containers.EmptyDatabaseAsync();
        await using var db = Open(database);
        await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261228100000_AddBabies", Ct);
        await ReadAsync(database, """
            INSERT INTO "Babies" ("Name", "Sex", "Notes", "SortOrder", "PutAway", "CreatedAt", "IsDeleted") VALUES ('Away', 'unspecified', '', 1, true, now(), false), ('Gone', 'unspecified', '', 2, false, now(), true);
            INSERT INTO "Medicines" ("Name", "IntervalHours", "MaxDosesPerPeriod", "PeriodHours", "Notes", "IsActive", "SortOrder", "CreatedAt", "UpdatedAt", "IsDeleted", "DeletedAt") VALUES
                ('Given', 4, 4, 24, '3 mL', true, 1, '2026-06-01Z', '2026-07-01Z', false, NULL), ('Stopped', 6, NULL, NULL, NULL, false, 2, '2026-06-02Z', NULL, false, NULL),
                ('Deleted, given', 8, NULL, NULL, NULL, true, 3, '2026-06-03Z', NULL, true, now()), ('Deleted, stopped', 8, NULL, NULL, NULL, false, 4, '2026-06-04Z', NULL, true, now());
            INSERT INTO "MedicationDoses" ("BabyId", "MedicineId", "AdministeredAt", "CreatedAt", "IsDeleted") SELECT 1, "Id", now() - interval '1 hour', now(), "IsDeleted" FROM "Medicines";
            """);
        const string Rest = """SELECT concat_ws('|', "Id", "Name", "IntervalHours", "MaxDosesPerPeriod", "PeriodHours", "Notes", "SortOrder", "CreatedAt", "UpdatedAt", "IsDeleted", "DeletedAt") FROM "Medicines" ORDER BY "Id" """;
        var (medicines, doses) = (await ReadAsync(database, Rest), await ReadAsync(database, """SELECT concat_ws('|', "Id", "MedicineId", "IsDeleted") FROM "MedicationDoses" ORDER BY "Id" """));
        await UpToHomesAsync(db);
        Assert.Equal(from baby in (int[])[1, 2, 3] from had in (string[])["1|true|false", "2|false|false", "3|true|true", "4|false|true"] select $"{baby}|{had}", await ReadAsync(database, HadBy));
        // None has limits or notes nobody gave, and an open page of before still saves.
        Assert.Equal(["0"], await ReadAsync(database, """SELECT count(*) FROM "MedicinesForBabies" WHERE num_nonnulls("IntervalHours", "MaxDosesPerPeriod", "PeriodHours", "Notes", "UpdatedAt") > 0"""));
        Assert.Equal(["0"], await ReadAsync(database, """SELECT count(*) FROM "MedicinesForBabies" f JOIN "Medicines" m ON m."Id" = f."MedicineId" WHERE f."CreatedAt" > coalesce(m."UpdatedAt", m."CreatedAt")"""));
        Assert.Equal(medicines, await ReadAsync(database, Rest));
        Assert.Equal(doses, await ReadAsync(database, """SELECT concat_ws('|', "Id", "MedicineId", "IsDeleted") FROM "MedicationDoses" ORDER BY "Id" """));
    }

    private const string Kept = "20261228190844_KeepTheVersionBefore", Dropped = "20261229213520_DropTheVersionBefore";

    /// <summary>With what kept two versions in step until 30 December 2026, and used since: medicines added, given and stopped, and the details changed.</summary>
    private async Task<string> KeptInStepAsync()
    {
        var database = await InTheOldShapeAsync("""{"Name":"Invented","Initial":"I","DateOfBirth":"2026-03-04","BirthWeightGrams":3420.5,"BirthHeightCm":51.25,"Sex":"female","Notes":"Eczema"}""");
        await using var db = Open(database);
        await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(Kept, Ct);
        await ReadAsync(database, """
            INSERT INTO "Medicines" ("Name", "IntervalHours", "SortOrder", "IsActive", "CreatedAt", "IsDeleted") VALUES ('By it', 4, 0, true, now(), false), ('By it, stopped', 4, 0, false, now(), false);
            UPDATE "MedicinesForBabies" SET "Given" = NOT "Given" WHERE "MedicineId" = 1;
            UPDATE "Babies" SET "Notes" = 'None now', "FormulaSettings" = '{"FeedsPerDay":8}';
            """);
        return database;
    }

    private static async Task DropAsync(string database)
    {
        await using var db = Open(database);
        await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync(Dropped, Ct);
    }

    /// <summary>Every row there is, whole, but for the column that goes unless it's asked for.</summary>
    private static async Task<List<string>> AllAsync(string database, bool column = false)
    {
        List<string> rows = [];
        foreach (var table in (await TablesAsync(database, "public")).Where(t => t != "__EFMigrationsHistory"))
            rows.AddRange((await ReadAsync(database, $"SELECT ({(column ? "to_jsonb(t)" : "to_jsonb(t) - 'IsActive'")})::text FROM \"{table}\" t")).Select(r => table + " " + r).Order(StringComparer.Ordinal));
        return rows;
    }

    // None of an extension's functions.
    private const string Bridge = """
        SELECT concat_ws(' ', (SELECT count(*) FROM pg_proc p WHERE p.pronamespace = 'public'::regnamespace AND NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = p.oid AND d.deptype = 'e')),
            (SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal), (SELECT count(*) FROM information_schema.columns WHERE table_name = 'Medicines' AND column_name = 'IsActive'))
        """;
    private const string Settings = """SELECT "Key" || ' ' || "Value" FROM "AppSettings" WHERE "Key" ~ '^(BabyProfile|FormulaSettings|Medicines)' ORDER BY "Key" """;

    /// <summary>All that's there stays: the two settings as they are, and with several children what the column said, which by then is no child's.</summary>
    [Theory, InlineData("one in agreement"), InlineData("two who differ"), InlineData("two, one of them deleted"), InlineData("none")]
    public async Task What_kept_the_version_before_running_goes_and_nothing_else_does(string children)
    {
        var database = await KeptInStepAsync();
        if (children.StartsWith("two", StringComparison.Ordinal))
            // What's so of the first is stopped, which changes nothing of the other's, and nobody has said of one medicine whether the second has it.
            await ReadAsync(database, $"""
                INSERT INTO "Babies" ("Name", "Sex", "Notes", "SortOrder", "PutAway", "CreatedAt", "IsDeleted") VALUES ('Jay', 'unspecified', '', 1, false, now(), {children.Contains("deleted")});
                INSERT INTO "MedicinesForBabies" ("BabyId", "MedicineId", "Given", "IntervalHours", "CreatedAt") SELECT 2, "Id", "Id" <> 1, 12, now() FROM "Medicines" WHERE "Id" <> 2;
                UPDATE "MedicinesForBabies" SET "Given" = NOT "Given" WHERE "BabyId" = 1;
                """);
        else if (children == "none")
            await ReadAsync(database, $"""TRUNCATE "Babies" CASCADE""");
        // The one the medicine is unsaid for is read as not given, and it's off: no difference.
        else await ReadAsync(database, """DELETE FROM "MedicinesForBabies" WHERE "MedicineId" = (SELECT "Id" FROM "Medicines" WHERE "Name" = 'By it, stopped')""");
        var (before, settings, medicines) = (await AllAsync(database), await ReadAsync(database, Settings), await ReadAsync(database, """SELECT concat("Id", ' ', "IsActive"::text) FROM "Medicines" ORDER BY "Id" """));
        Assert.Equal(["7 15 1"], await ReadAsync(database, Bridge));
        Assert.Equal(["BabyProfile", "FormulaSettings"], settings.Select(s => s.Split(' ')[0]));

        await DropAsync(database);
        Assert.Equal(["0 0 0"], await ReadAsync(database, Bridge));
        var after = await ReadAsync(database, Settings);
        Assert.Equal(settings, after.Take(2));
        Assert.Contains("\"Initial\"", after[0], StringComparison.Ordinal);
        var column = after.Skip(2).ToList();
        if (children == "one in agreement") Assert.Empty(column);
        else
        {
            var kept = System.Text.Json.JsonDocument.Parse(Assert.Single(column)["Medicines.IsActive.before ".Length..]).RootElement;
            Assert.Equal(medicines, kept.EnumerateObject().OrderBy(m => int.Parse(m.Name, System.Globalization.CultureInfo.InvariantCulture)).Select(m => $"{m.Name} {(m.Value.GetBoolean() ? "true" : "false")}"));
        }

        // Every row in every table is the same, whole, and there are no others.
        Assert.Equal(before.Order(StringComparer.Ordinal), (await AllAsync(database)).Where(r => !r.Contains("\"Medicines.IsActive.before\"", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    /// <summary>With one child the two are kept the same, so if they weren't, one of them would be wrong and nobody could say which afterwards.</summary>
    [Theory, InlineData("differs"), InlineData("unsaid")]
    public async Task If_the_only_childs_medicines_differ_it_stops_with_everything_still_there(string how)
    {
        var database = await KeptInStepAsync();
        // Given, and in step. Taken away a moment later, as the database would put them back in the same breath.
        await ReadAsync(database, """UPDATE "MedicinesForBabies" SET "Given" = true WHERE "MedicineId" IN (1, 2)""");
        await ReadAsync(database, how == "differs"
            ? """ALTER TABLE "MedicinesForBabies" DISABLE TRIGGER given_to_medicine; UPDATE "MedicinesForBabies" SET "Given" = false WHERE "MedicineId" IN (1, 2); ALTER TABLE "MedicinesForBabies" ENABLE TRIGGER given_to_medicine"""
            : """DELETE FROM "MedicinesForBabies" WHERE "MedicineId" IN (1, 2)""");
        var before = await AllAsync(database, column: true);
        var said = await Assert.ThrowsAsync<PostgresException>(() => DropAsync(database));
        // How many, and neither which nor whose.
        Assert.Equal("Whether a medicine is given is kept in two places, and they differ for 2. Nothing was changed.", said.MessageText);
        Assert.Null(said.Detail);
        Assert.Equal(before, await AllAsync(database, column: true));
        Assert.Equal(["7 15 1"], await ReadAsync(database, Bridge));
        Assert.Equal([Kept], await ReadAsync(database, """SELECT max("MigrationId") FROM "__EFMigrationsHistory" """));

        // Put right, it goes on.
        await ReadAsync(database, """UPDATE "Medicines" m SET "IsActive" = coalesce((SELECT f."Given" FROM "MedicinesForBabies" f WHERE f."MedicineId" = m."Id"), false)""");
        await DropAsync(database);
        Assert.Equal(["0 0 0"], await ReadAsync(database, Bridge));
    }

    /// <summary>The app's own services, but for the module's logger.</summary>
    private sealed class Heard(IServiceProvider app) : IServiceProvider, ILogger<FeedingModule>
    {
        public List<string> Said { get; } = [];
        public object? GetService(Type type) => type == typeof(ILogger<FeedingModule>) ? this : app.GetService(type);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (level == LogLevel.Warning) Said.Add(formatter(state, exception));
        }
    }
}
