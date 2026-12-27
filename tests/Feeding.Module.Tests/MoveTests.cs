using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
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
}
