using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer;

/// <summary>A home's tables in the parts that run here, as their contexts have them: what has to have a policy.</summary>
public sealed class HomesTables
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> bySchema = [], mixed = [];

    internal void Are(string schema, IReadOnlyList<string> tables, IReadOnlyList<string> notYet) => (bySchema[schema], mixed[schema]) = (tables, notYet);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> BySchema => bySchema;

    /// <summary>Those that hold a home's rows and have no policy, as they hold the installation's too: <see cref="PartDbContext.HasNoHomeYet"/>.</summary>
    public IReadOnlyList<string> Mixed => [.. mixed.SelectMany(s => s.Value.Select(t => $"{s.Key}.{t}")).Order(StringComparer.Ordinal)];
}

/// <summary>
/// PostgreSQL's own say in which home's rows a question may see (ADR-0028, section 3): a policy on every table of a home's, made from each part's model as Foyer starts, after its migrations. So a new table
/// has one from its first day and nobody writes it. It doesn't hold the tables' owner, whom a home that runs alone is connected as.
/// </summary>
/// <remarks>It isn't a migration, so that nothing has to be undone to go back a version, and turning it off is one word in the server's files: <c>Policies__On=false</c>.</remarks>
public static partial class HomePolicies
{
    public const string Name = "home", Setting = "Policies:On";

    /// <summary>What the policies ask. It says so when nobody has said a home, and <see cref="SaysTheHome"/> hears it.</summary>
    internal const string Asks = "asking_home", NoHome = "FY001";

    /// <summary>A home's tables of a context, by their names. Not one of another schema that it only reads, such as Foyer's people: that's seen to by whoever makes it.</summary>
    public static IReadOnlyList<string> TablesOf(IModel model, string schema)
    {
        ArgumentNullException.ThrowIfNull(model);
        return [.. model.GetEntityTypes().Where(t => t.GetRootType().IsKeptApart() && (t.GetSchema() ?? schema) == schema).Select(t => t.GetTableName()).OfType<string>().Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>A context's own tables that aren't kept apart yet.</summary>
    internal static IReadOnlyList<string> MixedOf(PartDbContext db, string schema) =>
        [.. db.Model.GetEntityTypes().Where(t => db.HasNoHomeYet(t.ClrType) && (t.GetSchema() ?? schema) == schema).Select(t => t.GetTableName()).OfType<string>().Distinct().Order(StringComparer.Ordinal)];

    private static string Quoted(string name) => '"' + name.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';

    private static string Words(string text) => '\'' + text.Replace("'", "''", StringComparison.Ordinal) + '\'';

    private static string Body(string schema) => $"""

        DECLARE
            home text := current_setting('{SaysTheHome.Setting}', true);
        BEGIN
            IF home IS NULL OR home = '' THEN
                RAISE WARNING 'Foyer asked {schema}.% for no home', told USING ERRCODE = '{NoHome}';
                RETURN NULL;
            END IF;
            RETURN home::uuid;
        END
        """;

    /// <summary>
    /// Turns on what's missing, or all of it off. A table at a time, each in a moment of its own, and never waiting for one for longer than a second, as whoever comes after would wait too.
    /// Where all is as it should be, nothing is touched.
    /// </summary>
    /// <param name="owner">Open, as whoever owns the tables.</param>
    /// <returns>The tables somebody was using all the while. They're tried again at the next start.</returns>
    public static async Task<IReadOnlyList<string>> KeepAsync(NpgsqlConnection owner, string schema, IReadOnlyList<string> tables, bool on, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (on && (string?)await AskAsync(owner, $"SELECT p.prosrc FROM pg_proc p WHERE p.pronamespace = {Words(schema)}::regnamespace AND p.proname = '{Asks}'", ct) != Body(schema))
            // In a sub-select of the policy, so it's asked once for a question and not for each row.
            await DoAsync(owner, $"CREATE OR REPLACE FUNCTION {Quoted(schema)}.{Asks}(told text) RETURNS uuid LANGUAGE plpgsql STABLE PARALLEL SAFE AS $foyer${Body(schema)}$foyer$", ct);
        var busy = new List<string>();
        foreach (var table in await LacksAsync(owner, schema, tables, on, ct))
        {
            var name = $"{Quoted(schema)}.{Quoted(table)}";
            var change = on
                ? $"DROP POLICY IF EXISTS {Name} ON {name}; CREATE POLICY {Name} ON {name} USING ({HomesApart.Column} = (SELECT {Quoted(schema)}.{Asks}({Words(table)}))); ALTER TABLE {name} ENABLE ROW LEVEL SECURITY"
                : $"ALTER TABLE {name} DISABLE ROW LEVEL SECURITY";
            if (!await InAMomentAsync(owner, change, ct)) busy.Add($"{schema}.{table}");
        }

        return busy;
    }

    /// <summary>Those of the tables that aren't as they should be: on, held by this policy and by no other that lets more through. Or still on.</summary>
    public static async Task<IReadOnlyList<string>> LacksAsync(NpgsqlConnection connection, string schema, IReadOnlyList<string> tables, bool on, CancellationToken ct)
    {
        // With nothing but PostgreSQL's own in the way it looks, it writes every name out in full.
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            BEGIN; SET LOCAL search_path TO pg_catalog;
            SELECT c.relname::text FROM pg_class c WHERE c.relnamespace = (SELECT oid FROM pg_namespace WHERE nspname = @schema) AND c.relname = ANY (@tables)
              AND {(on ? $"""
                 (NOT c.relrowsecurity OR (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid AND p.polpermissive) <> 1 OR NOT EXISTS (
                    SELECT FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = '{Name}' AND p.polcmd = '*' AND p.polpermissive AND p.polroles = ARRAY[0::oid] AND p.polwithcheck IS NULL
                      AND pg_get_expr(p.polqual, p.polrelid) = format('({HomesApart.Column} = ( SELECT %I.{Asks}(%L::text) AS {Asks}))', @schema, c.relname)))
                 """ : "c.relrowsecurity")} ORDER BY 1;
            COMMIT
            """;
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("tables", tables.ToArray());
        var lacks = new List<string>();
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) lacks.Add(rows.GetString(0));
        return lacks;
    }

    /// <summary>What the one who asks while Foyer runs needs, when that isn't the owner: to read and write the rows. Not to empty a table, which no policy stops.</summary>
    public static async Task LetAsync(NpgsqlConnection owner, string schema, string user, CancellationToken ct)
    {
        var (s, to) = (Quoted(schema), Quoted(user));
        await DoAsync(owner, $"GRANT USAGE ON SCHEMA {s} TO {to}; GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA {s} TO {to}; GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {s} TO {to}", ct);
    }

    /// <summary>Why this Foyer may hold one home and no more: what keeps homes apart doesn't hold whoever it's connected as, or isn't on every table. Null when it may.</summary>
    /// <param name="asking">Open, as whoever Foyer asks as.</param>
    public static async Task<string?> WhyOneHomeAsync(NpgsqlConnection asking, IReadOnlyDictionary<string, IReadOnlyList<string>> tables, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (await AskAsync(asking, "SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user", ct) is not false) return "Foyer is connected to its database as a user whom nothing there keeps from any row.";
        foreach (var (schema, names) in tables.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            await using var owns = asking.CreateCommand();
            owns.CommandText = "SELECT EXISTS (SELECT FROM pg_class c WHERE c.relnamespace = (SELECT oid FROM pg_namespace WHERE nspname = @schema) AND c.relname = ANY (@tables) AND pg_has_role(c.relowner, 'MEMBER'))";
            owns.Parameters.AddWithValue("schema", schema);
            owns.Parameters.AddWithValue("tables", names.ToArray());
            if (await owns.ExecuteScalarAsync(ct) is not false) return "Foyer is connected to its database as the owner of its tables, whom no policy holds.";
            if (await LacksAsync(asking, schema, names, true, ct) is { Count: > 0 } lacks) return $"{schema} has tables without the policy that keeps homes apart: {string.Join(", ", lacks.Take(5))}{(lacks.Count > 5 ? $" and {lacks.Count - 5} more" : "")}.";
        }

        return null;
    }

    /// <summary>Everything off at once, whoever's table it is: the way back when a policy hides something. Nothing is deleted, and it's refused where there are two homes.</summary>
    public static async Task<(int Off, string? Why)> AllOffAsync(NpgsqlConnection owner, CancellationToken ct)
    {
        if (await AskAsync(owner, "SELECT count(*) FROM home.households", ct) is long and > 1) return (0, "There's more than one home here, and this is what keeps them apart.");
        var on = new List<(string Schema, string Table)>();
        await using (var ask = owner.CreateCommand())
        {
            ask.CommandText = $"SELECT n.nspname::text, c.relname::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_policy p ON p.polrelid = c.oid AND p.polname = '{Name}' WHERE c.relrowsecurity ORDER BY 1, 2";
            await using var rows = await ask.ExecuteReaderAsync(ct);
            while (await rows.ReadAsync(ct)) on.Add((rows.GetString(0), rows.GetString(1)));
        }

        var busy = new List<string>();
        foreach (var part in on.GroupBy(t => t.Schema)) busy.AddRange(await KeepAsync(owner, part.Key, [.. part.Select(t => t.Table)], false, ct));
        return (on.Count - busy.Count, busy.Count == 0 ? null : $"Somebody was using {string.Join(", ", busy)}. Run it again.");
    }

    private static async Task<bool> InAMomentAsync(NpgsqlConnection owner, string change, CancellationToken ct)
    {
        for (var tries = 0; tries < 10; tries++)
        {
            try
            {
                await DoAsync(owner, $"BEGIN; SET LOCAL lock_timeout = '1s'; {change}; COMMIT", ct);
                return true;
            }
            catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
            {
                await DoAsync(owner, "ROLLBACK", ct);
                // Whoever waited behind this goes first.
                await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
            }
        }

        return false;
    }

    private static async Task DoAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<object?> AskAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "These tables were in use, so what keeps homes apart isn't on them yet: {Tables}. It's tried again at the next start, and matters only where there's more than one home.")]
    internal static partial void Busy(ILogger logger, string tables);

    [LoggerMessage(Level = LogLevel.Error, Message = "A fault of Foyer's: {What} was asked for no home, so nothing was found. Whatever asked has to say which home it's for (CurrentHome).")]
    internal static partial void AskedForNoHome(ILogger logger, string what);
}
