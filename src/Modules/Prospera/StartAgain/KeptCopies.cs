using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Prospera.Server.Budgets;
using Prospera.Server.Categories;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.StartAgain;

/// <summary>What a copy holds, to tell one from another.</summary>
public readonly record struct KeptCounts(int Accounts, int Transactions);

/// <summary>Someone else holds what is needed, and hasn't let go in the time there is: a save, another clear, a backup, or the database's own housekeeping.</summary>
internal sealed class ProsperaBusyException : Exception;

/// <summary>What was kept can't go back into Prospera's tables as they are now.</summary>
internal sealed class CopyDoesNotFitException(Exception? inner = null) : Exception("A kept copy doesn't fit the tables.", inner);

/// <summary>
/// Copies of all of Prospera's records, each in a schema of its own: made before everything is cleared or something is put back, and dropped by
/// <see cref="KeptCopyCleaner"/>. The tables and their columns come from the database's own catalogue, so one that a migration adds is copied and
/// cleared too. Everything here is part of the caller's transaction. Each copy has the list of migrations it was made under, and goes back only
/// when every one since has said that it can (<see cref="CopiesFitAttribute"/>).
/// </summary>
public sealed class KeptCopies(ProsperaDbContext db, HouseholdClock clock)
{
    /// <summary>
    /// Tables that are neither copied nor cleared: the list of migrations, the version that only ever moves forward, the record of who did this,
    /// and the day the home's weeks start on, which no record depends on.
    /// </summary>
    public static readonly IReadOnlyList<string> LeftAlone = ["__EFMigrationsHistory", "household_version", "start_agains", "week_changes"];

    /// <summary>How long it may take in all, once it has begun.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    /// <summary>How long it waits for whoever is saving something.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private const string Prefix = "prospera_kept_";

    /// <summary>The list of migrations. A copy has its own, to compare: it never goes back.</summary>
    private const string Migrations = "__EFMigrationsHistory";

    /// <summary>One at a time, and never while a copy is being dropped.</summary>
    public async Task TakeTurnAsync(CancellationToken ct)
    {
        await RunAsync($"SET LOCAL lock_timeout = '{(int)Wait.TotalMilliseconds}ms'", ct);
        await RunAsync("LOCK TABLE start_agains IN SHARE ROW EXCLUSIVE MODE", ct);
    }

    private async Task TakeCategoriesTurnAsync(CancellationToken ct)
    {
        try
        {
            await db.TakeTurnAsync(StarterCategories.Turn, ct);
        }
        catch (Exception ex) when ((ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState is PostgresErrorCodes.LockNotAvailable)
        {
            throw new ProsperaBusyException();
        }
    }

    /// <summary>Keeps what is there as <paramref name="copy"/>, and leaves what a new Prospera starts with.</summary>
    public async Task<KeptCounts> ClearAsync(Guid copy, CancellationToken ct)
    {
        // Before the tables are held: whoever has this turn waits for one of them next.
        await TakeCategoriesTurnAsync(ct);
        var tables = await TablesAsync(ct);
        var counts = await KeepAsync(tables, copy, ct);
        await EmptyAsync(tables, ct);
        await db.AddStarterCategoriesAsync(ct);
        await db.AddMissingBudgetsAsync(clock.Today(), ct);
        await CheckAsync(ct);
        return counts;
    }

    /// <summary>Keeps what is there as <paramref name="copy"/>, and puts <paramref name="from"/> in its place.</summary>
    public async Task<KeptCounts> PutBackAsync(Guid from, Guid copy, CancellationToken ct)
    {
        var tables = await TablesAsync(ct);
        var kept = await ColumnsAsync(SchemaOf(from), ct);
        var now = await ColumnsAsync(null, ct);
        // Every record goes back whole and as it was meant, or none does.
        if (!kept.Remove(Migrations) || !CopiesFitAttribute.Allows(await MigrationsAsync($"{Quoted(SchemaOf(from))}.", ct), await MigrationsAsync("", ct), db.GetService<IMigrationsAssembly>().Migrations)
            || kept.Count == 0 || kept.Any(t => !tables.Contains(t.Key) || t.Value.Any(c => !now[t.Key].TryGetValue(c.Key, out var type) || !Fits(c.Value, type))))
        {
            throw new CopyDoesNotFitException();
        }

        var counts = await KeepAsync(tables, copy, ct);
        await EmptyAsync(tables, ct);
        try
        {
            foreach (var table in tables.Where(kept.ContainsKey))
            {
                var columns = string.Join(", ", kept[table].Keys.Select(Quoted));
                // The ids that count up go back as they were. What counts them has only gone on since, so none is given out twice.
                var put = await RunAsync($"INSERT INTO {Quoted(table)} ({columns}) OVERRIDING SYSTEM VALUE SELECT {columns} FROM {Quoted(SchemaOf(from))}.{Quoted(table)}", ct);
                if (put != await CountAsync($"{Quoted(SchemaOf(from))}.{Quoted(table)}", ct)) throw new InvalidOperationException("Not every row went back.");
            }

            await CheckAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState[..2] is "22" or "23")
        {
            // A rule that came since, which some of its rows break.
            throw new CopyDoesNotFitException(ex);
        }

        await DropAsync(from, ct);
        return counts;
    }

    /// <summary>Deletes a copy for good.</summary>
    public Task DropAsync(Guid copy, CancellationToken ct) => RunAsync($"DROP SCHEMA IF EXISTS {Quoted(SchemaOf(copy))} CASCADE", ct);

    private static string SchemaOf(Guid copy) => $"{Prefix}{copy:N}";

    private async Task<KeptCounts> KeepAsync(IReadOnlyList<string> tables, Guid copy, CancellationToken ct)
    {
        await HoldAsync(tables, ct);
        // People were told that an uploaded file is soon gone, so none is kept for as long as a copy is. And nobody's agreement to assistants comes back
        // without their being asked.
        await RunAsync("UPDATE imports SET state = 'Discarded', content = NULL WHERE state = 'Draft'", ct);
        await RunAsync("UPDATE share_reports SET state = 'Discarded', content = NULL WHERE state = 'Draft'", ct);
        await RunAsync("DELETE FROM import_files", ct);
        await RunAsync("DELETE FROM assistant_agreements", ct);
        // Nor does a bank feed begin again by itself: a copy has none of the keys, so putting it back asks for them.
        await RunAsync("UPDATE feed_connections SET secret = NULL, trouble = 'KeyLost' WHERE secret IS NOT NULL", ct);

        // What was on its way then has long settled once a copy is put back.
        await RunAsync("DELETE FROM feed_pending", ct);
        await RunAsync("UPDATE feed_accounts SET pending_read_at = NULL WHERE pending_read_at IS NOT NULL", ct);

        await RunAsync($"CREATE SCHEMA {Quoted(SchemaOf(copy))}", ct);
        await RunAsync($"CREATE TABLE {Quoted(SchemaOf(copy))}.{Quoted(Migrations)} AS SELECT * FROM {Quoted(Migrations)}", ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in tables)
        {
            var into = $"{Quoted(SchemaOf(copy))}.{Quoted(table)}";
            await RunAsync($"CREATE TABLE {into} AS SELECT * FROM {Quoted(table)}", ct);
            rows[table] = await CountAsync(into, ct);
            if (rows[table] != await CountAsync(Quoted(table), ct)) throw new InvalidOperationException("Not every row was copied.");
        }

        return new((int)rows["accounts"], (int)rows["transactions"]);
    }

    /// <summary>
    /// Keeps everybody from writing, while reading goes on. All the locks at once or none of them: one that waited while it held some could wait
    /// for somebody who waits for it.
    /// </summary>
    private async Task HoldAsync(IReadOnlyList<string> tables, CancellationToken ct)
    {
        var until = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            await Held().CreateSavepointAsync("hold", ct);
            try
            {
                await RunAsync($"LOCK TABLE {string.Join(", ", tables.Select(Quoted))} IN EXCLUSIVE MODE NOWAIT", ct);
                return;
            }
            catch (ProsperaBusyException)
            {
                // By itself: after an error PostgreSQL takes nothing else first.
                await Held().RollbackToSavepointAsync("hold", ct);
                if (until.Elapsed > Wait) throw;
                await Task.Delay(100, ct);
            }
        }
    }

    /// <summary>
    /// Row by row: TRUNCATE would also take the rows away from whoever is in the middle of reading them, and leave them half of a household.
    /// </summary>
    private async Task EmptyAsync(IReadOnlyList<string> tables, CancellationToken ct)
    {
        foreach (var table in tables.Reverse()) await RunAsync($"DELETE FROM {Quoted(table)}", ct);
    }

    /// <summary>What is only checked at the end of a transaction is checked now, while it can still be answered in words.</summary>
    private Task CheckAsync(CancellationToken ct) => RunAsync("SET CONSTRAINTS ALL IMMEDIATE", ct);

    /// <summary>The tables to copy and clear, each after those it refers to. Every one of Foyer's parts shares the database, so it first makes sure whose they are.</summary>
    private async Task<IReadOnlyList<string>> TablesAsync(CancellationToken ct)
    {
        if ((await ReadAsync("SELECT coalesce(current_schema()::text, ''), '', ''", ct))[0].Item1 != ProsperaModule.Id) throw new InvalidOperationException("This connection isn't on Prospera's own tables.");
        // Clearing could take another part's rows with it, or be stopped half way by them.
        var across = await ReadAsync(
            """
            SELECT c.conname::text, '', '' FROM pg_constraint c JOIN pg_class a ON a.oid = c.conrelid JOIN pg_class b ON b.oid = c.confrelid
            WHERE c.contype = 'f' AND (a.relnamespace = current_schema()::regnamespace) <> (b.relnamespace = current_schema()::regnamespace)
            """, ct);
        if (across.Count > 0) throw new InvalidOperationException("A table of another part refers to one of Prospera's, or the other way round.");

        var left = (await ReadAsync("SELECT relname::text, '', '' FROM pg_class WHERE relkind IN ('r', 'p') AND NOT relispartition AND relnamespace = current_schema()::regnamespace", ct))
            .Select(r => r.Item1).Except(LeftAlone).Order(StringComparer.Ordinal).ToList();
        var refers = (await ReadAsync(
            """
            SELECT a.relname::text, b.relname::text, '' FROM pg_constraint c JOIN pg_class a ON a.oid = c.conrelid JOIN pg_class b ON b.oid = c.confrelid
            WHERE c.contype = 'f' AND a.oid <> b.oid AND a.relnamespace = current_schema()::regnamespace
            """, ct)).ToLookup(r => r.Item1, r => r.Item2);
        var ordered = new List<string>();
        while (left.Count > 0)
        {
            var next = left.Where(t => !refers[t].Any(left.Contains)).ToList();
            if (next.Count == 0) throw new InvalidOperationException("Tables that refer to each other in a circle can't be put in order.");
            ordered.AddRange(next);
            left = [.. left.Except(next)];
        }

        return ordered;
    }

    /// <summary>Each table of a schema with its columns' types, but for what the database works out itself. Null for Prospera's own.</summary>
    private async Task<Dictionary<string, Dictionary<string, string>>> ColumnsAsync(string? schema, CancellationToken ct) =>
        (await ReadAsync(
            $"""
            SELECT c.relname::text, a.attname::text, a.atttypid::regtype::text
            FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = '' AND n.nspname = {(schema is null ? "current_schema()" : $"'{schema}'")}
            """, ct)).GroupBy(r => r.Item1).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Item2, r => r.Item3));

    /// <summary>The same type, or one that holds every value of it. A text that is too long now is found when it goes in.</summary>
    private static bool Fits(string was, string now) =>
        was == now || (was, now) is ("smallint", "integer" or "bigint") or ("integer", "bigint") or ("character varying", "text");

    private async Task<List<string>> MigrationsAsync(string schema, CancellationToken ct) =>
        [.. (await ReadAsync($"SELECT \"MigrationId\"::text, '', '' FROM {schema}{Quoted(Migrations)}", ct)).Select(r => r.Item1)];

    private async Task<long> CountAsync(string table, CancellationToken ct)
    {
        await using var command = Command($"SELECT count(*) FROM {table}");
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    private async Task<int> RunAsync(string sql, CancellationToken ct)
    {
        await using var command = Command(sql);
        try
        {
            return await command.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            throw new ProsperaBusyException();
        }
    }

    private async Task<List<(string, string, string)>> ReadAsync(string sql, CancellationToken ct)
    {
        await using var command = Command(sql);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<(string, string, string)>();
        while (await reader.ReadAsync(ct)) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return rows;
    }

    // Names can't be parameters. They are the catalogue's own or made of an id here, never what somebody typed.
    private DbCommand Command(string sql)
    {
        Held();
        var command = db.CommandOfItsOwn(sql);
        command.CommandTimeout = (int)Longest.TotalSeconds;
        return command;
    }

    private IDbContextTransaction Held() => db.Database.CurrentTransaction ?? throw new InvalidOperationException("This needs a transaction.");

    private static string Quoted(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
