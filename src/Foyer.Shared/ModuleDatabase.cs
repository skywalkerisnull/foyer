using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer;

/// <summary>One database, a schema for each part. A part's context maps only its own.</summary>
public static class ModuleDatabase
{
    // Containers starting together take turns: two creating one schema at the same moment would both fail.
    private const long MigrationLock = 0x466f7965_724d6967; // "FoyerMig"

    public static IServiceCollection AddModuleDatabase<TContext>(this IServiceCollection services, string schema) where TContext : DbContext =>
        services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), n => n.MigrationsHistoryTable("__migrations", schema)));

    public static Task MigrateAsync<TContext>(IServiceProvider services, CancellationToken ct) where TContext : DbContext => InTurnAsync(services, async () =>
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TContext>().Database.MigrateAsync(ct);
    }, ct);

    /// <summary>One container at a time, for what must be made only once.</summary>
    public static async Task InTurnAsync(IServiceProvider services, Func<Task> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var turn = await services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(ct);
        await using (var take = new NpgsqlCommand($"SELECT pg_advisory_lock({MigrationLock})", turn) { CommandTimeout = 120 }) await take.ExecuteNonQueryAsync(ct);
        try
        {
            await work();
        }
        finally
        {
            await using var give = new NpgsqlCommand($"SELECT pg_advisory_unlock({MigrationLock})", turn);
            await give.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
