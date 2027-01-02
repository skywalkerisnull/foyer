using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer;

/// <summary>One database, a schema for each part. A part's context maps only its own.</summary>
public static class ModuleDatabase
{
    // Containers starting together take turns: two creating one schema at the same moment would both fail.
    private const long MigrationLock = 0x466f7965_724d6967; // "FoyerMig"

    public static IServiceCollection AddModuleDatabase<TContext>(this IServiceCollection services, string schema) where TContext : DbContext =>
        services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), n => n.MigrationsHistoryTable("__migrations", schema)).AddInterceptors(RowLockInterceptor.Instance, new TakenBackInterceptor(sp)));

    /// <summary>
    /// For a part that was an application of its own: its connections look in its schema first, so its model, its SQL and the
    /// migrations it already has keep their plain names. A part written for Foyer names its schema in its model instead.
    /// </summary>
    public static IServiceCollection AddModuleDatabaseOfItsOwn<TContext>(this IServiceCollection services, IConfiguration configuration, string schema) where TContext : DbContext
    {
        services.AddKeyedSingleton(schema, (_, _) =>
        {
            var c = Limited(configuration.GetConnectionString("foyer") ?? "", 10);
            (c.SearchPath, c.ApplicationName) = (schema, "foyer-" + schema);
            return new NpgsqlDataSourceBuilder(c.ConnectionString).Build();
        });
        return services.AddDbContext<TContext>((sp, o) => o.UseNpgsql(sp.GetRequiredKeyedService<NpgsqlDataSource>(schema), n => n.MigrationsHistoryTable("__EFMigrationsHistory", schema)).AddInterceptors(RowLockInterceptor.Instance, new TakenBackInterceptor(sp)));
    }

    /// <summary>ARCH-025/026: an explicit pool, a client timeout and how long a connection is kept unused, unless the settings give their own.</summary>
    public static NpgsqlConnectionStringBuilder Limited(string said, int pool)
    {
        // Its ContainsKey is true for anything it knows, so ask for what was written.
        var written = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = said };
        var c = new NpgsqlConnectionStringBuilder(said);
        if (!written.ContainsKey("Maximum Pool Size")) c.MaxPoolSize = pool;
        if (!written.ContainsKey("Command Timeout")) c.CommandTimeout = 15;
        // Every pool fills in a burst at a start. Npgsql keeps what isn't used for five minutes, which can use up a PostgreSQL that's shared.
        if (!written.ContainsKey("Connection Idle Lifetime")) c.ConnectionIdleLifetime = 60;
        return c;
    }

    /// <summary>For <see cref="AddModuleDatabaseOfItsOwn"/>: its schema must be there before its first table.</summary>
    public static async Task MigrateItsOwnAsync<TContext>(IServiceProvider services, string schema, CancellationToken ct) where TContext : DbContext
    {
        await InTurnAsync(services, async () =>
        {
            await using var command = services.GetRequiredService<NpgsqlDataSource>().CreateCommand($"CREATE SCHEMA IF NOT EXISTS {schema}");
            await command.ExecuteNonQueryAsync(ct);
        }, ct);
        await MigrateAsync<TContext>(services, ct);
    }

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
