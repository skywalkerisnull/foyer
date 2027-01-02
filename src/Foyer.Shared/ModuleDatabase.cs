using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer;

/// <summary>One database, a schema for each part. A part's context maps only its own.</summary>
public static class ModuleDatabase
{
    // Containers starting together take turns: two creating one schema at the same moment would both fail.
    private const long MigrationLock = 0x466f7965_724d6967; // "FoyerMig"

    /// <summary>The one pool, for every part in this container (ADR-0028, sections 4 and 5). Nothing else makes one.</summary>
    public static NpgsqlDataSource Pool(string said) => new NpgsqlDataSourceBuilder(Limited(said, 20).ConnectionString).Build();

    /// <summary>For a part whose model names its schema.</summary>
    public static IServiceCollection AddModuleDatabase<TContext>(this IServiceCollection services, string schema) where TContext : PartDbContext =>
        services.AddDbContext<TContext>((sp, o) => o.UseModuleDatabase(sp, schema, "__migrations", "public")).WithTables<TContext>(schema);

    /// <summary>
    /// For a part that was an application of its own: its questions look in its schema first, so its model, its SQL and the
    /// migrations it already has keep their plain names. A part written for Foyer names its schema in its model instead.
    /// </summary>
    public static IServiceCollection AddModuleDatabaseOfItsOwn<TContext>(this IServiceCollection services, string schema) where TContext : PartDbContext =>
        services.AddDbContext<TContext>((sp, o) => o.UseModuleDatabaseOfItsOwn(sp, schema)).WithTables<TContext>(schema);

    /// <summary>The same, where a part makes its contexts from a factory.</summary>
    /// <param name="services">What the part is given.</param>
    /// <param name="schema">The part's own.</param>
    /// <param name="schemas">When its own schema isn't all that it looks in.</param>
    public static IServiceCollection AddModuleDatabaseFactoryOfItsOwn<TContext>(this IServiceCollection services, string schema, string? schemas = null) where TContext : PartDbContext =>
        services.AddDbContextFactory<TContext>((sp, o) => o.UseModuleDatabaseOfItsOwn(sp, schema, schemas)).WithTables<TContext>(schema);

    private static IServiceCollection WithTables<TContext>(this IServiceCollection services, string schema) where TContext : PartDbContext
    {
        PartTables.Add<TContext>(services, schema);
        return services;
    }

    private static void UseModuleDatabaseOfItsOwn(this DbContextOptionsBuilder options, IServiceProvider services, string schema, string? schemas = null) =>
        options.UseModuleDatabase(services, schema, "__EFMigrationsHistory", schemas ?? schema);

    private static void UseModuleDatabase(this DbContextOptionsBuilder options, IServiceProvider services, string schema, string history, string schemas) =>
        // The lock first: it looks for its tag where the question begins.
        options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>(), n => n.MigrationsHistoryTable(history, schema)).AddInterceptors(RowLockInterceptor.Instance, new SaysTheHome(schemas));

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
        if (!written.ContainsKey("Application Name")) c.ApplicationName = "foyer";
        // Working out a faster way takes longer than most questions do: 289 ms in place of 56, for one of Prospera's.
        c.Options = $"{c.Options} -c jit=off".TrimStart();
        // Whatever was written: a connection forgets its home when it goes back. An error never quotes the row that failed.
        (c.NoResetOnClose, c.IncludeErrorDetail) = (false, false);
        return c;
    }

    /// <summary>
    /// A connection outside the pool, which goes when it's closed: for whoever owns the tables, who makes them and changes them for every home at once, and for what listens for as long as Foyer runs.
    /// It says no home.
    /// </summary>
    public static NpgsqlConnection OutsideThePool(this NpgsqlDataSource data, string? schemas = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var one = data.CreateConnection();
        return one.CloneWith(new NpgsqlConnectionStringBuilder(data.ConnectionString) { Pooling = false, SearchPath = schemas }.ConnectionString);
    }

    /// <summary>For <see cref="AddModuleDatabaseOfItsOwn"/>: its schema must be there before its first table.</summary>
    public static async Task MigrateItsOwnAsync<TContext>(IServiceProvider services, string schema, CancellationToken ct, string? schemas = null) where TContext : PartDbContext
    {
        await InTurnAsync(services, async () =>
        {
            await using var connection = services.GetRequiredService<NpgsqlDataSource>().OutsideThePool();
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand($"CREATE SCHEMA IF NOT EXISTS {schema}", connection);
            await command.ExecuteNonQueryAsync(ct);
        }, ct);
        await AsOwnerAsync<TContext>(services, schemas ?? schema, db => db.Database.MigrateAsync(ct), ct);
    }

    public static Task MigrateAsync<TContext>(IServiceProvider services, CancellationToken ct) where TContext : PartDbContext => AsOwnerAsync<TContext>(services, null, db => db.Database.MigrateAsync(ct), ct);

    /// <summary>In turn, and as the owner of the tables: for making and changing them.</summary>
    /// <param name="schemas">Where it looks, when the model doesn't say.</param>
    public static Task AsOwnerAsync<TContext>(IServiceProvider services, string? schemas, Func<TContext, Task> work, CancellationToken ct) where TContext : PartDbContext => InTurnAsync(services, async () =>
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var connection = services.GetRequiredService<NpgsqlDataSource>().OutsideThePool(schemas);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        db.Database.SetDbConnection(connection);
        await work(db);
    }, ct);

    /// <summary>One container at a time, for what must be made only once.</summary>
    public static async Task InTurnAsync(IServiceProvider services, Func<Task> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var turn = services.GetRequiredService<NpgsqlDataSource>().OutsideThePool();
        await turn.OpenAsync(ct);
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
