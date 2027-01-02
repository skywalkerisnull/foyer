using Npgsql;

namespace Prospera.Server.Data;

/// <summary>What Prospera's tables need of the database around their schema.</summary>
internal static class ProsperaDatabase
{
    /// <summary>
    /// The extension belongs to the whole database, so it goes in <c>public</c>. The migration that uses it asks for it "if not exists",
    /// and by itself would put it in Prospera's schema, which its connections look in. What it adds is found by the types it is for, so
    /// the exclusion constraints need no <c>public</c> in the search path.
    /// </summary>
    public static async Task PrepareAsync(IServiceProvider services, CancellationToken ct)
    {
        if (await ModuleDatabase.IsOwnerAsync(services, ct)) await ModuleDatabase.InTurnAsync(services, () => ExtendAsync(services, ct), ct);
    }

    private static async Task ExtendAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var connection = ModuleDatabase.AsOwner(services);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS btree_gist WITH SCHEMA public", connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>After the migrations: what is remembered goes by a trigger on every one of Prospera's tables, and on nobody else's.</summary>
    public static async Task WatchAsync(IServiceProvider services, CancellationToken ct)
    {
        if (await ModuleDatabase.IsOwnerAsync(services, ct)) await ModuleDatabase.AsOwnerAsync<ProsperaDbContext>(services, ProsperaModule.Id, db => HouseholdVersion.WatchEveryTableAsync(db, ct), ct);
    }
}
