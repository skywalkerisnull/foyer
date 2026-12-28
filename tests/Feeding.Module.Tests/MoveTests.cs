using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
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
            await old.Database.MigrateAsync(Ct);
            old.FeedingEntries.Add(new() { DateTime = DateTime.UtcNow.AddHours(-2), IsEBM = true, AmountEBM = "110" });
            await old.SaveChangesAsync(Ct);
            await old.Database.ExecuteSqlRawAsync("""INSERT INTO "DataProtectionKeys" ("FriendlyName", "Xml") VALUES ('k', '<key/>')""", Ct);
        }

        var history = await ReadAsync(database, "SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\" ORDER BY 1");
        await ReadAsync(database, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "to-its-own-schema.sql"), Ct));

        await using var app = await FeedingApp.StartAsync(containers, database);
        Assert.Empty(await TablesAsync(database, "public"));
        Assert.Equal(["0"], await ReadAsync(database, "SELECT count(*) FROM feeding.\"DataProtectionKeys\""));
        Assert.Equal(history, await ReadAsync(database, "SELECT \"MigrationId\" FROM feeding.\"__EFMigrationsHistory\" ORDER BY 1"));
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
        Assert.Contains("20261227113526_AddLumenClientIds", await ReadAsync(database, "SELECT \"MigrationId\" FROM feeding.\"__EFMigrationsHistory\""));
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
}
