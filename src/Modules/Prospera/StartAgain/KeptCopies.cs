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
/// Copies of all of a home's records, as rows with the home in them (<see cref="KeptRowEntity"/>): made before everything is cleared or something is put back, and deleted by
/// <see cref="KeptCopyCleaner"/>. The tables and their columns come from the database's own catalogue, so one that a migration adds is copied and
/// cleared too. Everything here is part of the caller's transaction, is about the home it's for, and lets the others go on. Each copy has the list of migrations it was made under, and goes back only
/// when every one since has said that it can (<see cref="CopiesFitAttribute"/>).
/// </summary>
/// <remarks>The versions before made each copy a schema of its own. Those can be put back until their days are over, and are dropped then.</remarks>
public sealed class KeptCopies(ProsperaDbContext db, HouseholdClock clock, IPeople foyer)
{
    /// <summary>
    /// Tables that are neither copied nor cleared: the list of migrations, the version that only ever moves forward, the record of who did this and what it kept,
    /// and the day the home's weeks start on, which no record depends on.
    /// </summary>
    public static readonly IReadOnlyList<string> LeftAlone = ["__EFMigrationsHistory", "household_version", "kept_rows", "kept_tables", "start_agains", "week_changes"];

    /// <summary>How long it may take in all, once it has begun.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    /// <summary>How long it waits for whoever is saving something.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>What a schema of the versions before is called, with the copy's id after it.</summary>
    private const string Prefix = "prospera_kept_";

    /// <summary>The column each table has that isn't kept: whatever goes back is the home's that puts it back.</summary>
    private const string Home = "household_id";

    private const string People = "people", HomePerson = "person_id";

    /// <summary>The list of migrations. A copy has its own, to compare: it never goes back.</summary>
    private const string Migrations = "__EFMigrationsHistory";

    /// <summary>One at a time in a home, and never while a copy is being deleted.</summary>
    public async Task TakeTurnAsync(CancellationToken ct)
    {
        Held();
        await db.WaitAtMostAsync(Wait, ct);
        try
        {
            await db.TakeTurnAsync($"prospera.start-again:{CurrentHome.Id}", ct);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            throw new ProsperaBusyException();
        }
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
        var now = await ColumnsAsync(null, ct);
        var list = await db.KeptTables.AsNoTracking().Where(t => t.CopyId == from).ToDictionaryAsync(t => t.Name, ct);
        var old = list.Count == 0;
        var kept = old ? await ColumnsAsync(SchemaOf(from), ct) : list.ToDictionary(t => t.Key, t => t.Value.Columns.Zip(t.Value.Types).ToDictionary(c => c.First, c => c.Second));
        // Every record goes back whole and as it was meant, or none does.
        if (!kept.Remove(Migrations) || !CopiesFitAttribute.Allows(await MigrationsAsync(old ? $"{Quoted(SchemaOf(from))}.{Quoted(Migrations)}" : Rows(from, Migrations), ct), await MigrationsAsync(Quoted(Migrations), ct), db.GetService<IMigrationsAssembly>().Migrations)
            || kept.Count == 0 || kept.Any(t => !tables.Contains(t.Key) || t.Value.Any(c => !now[t.Key].TryGetValue(c.Key, out var type) || !Fits(c.Value, type))))
        {
            throw new CopyDoesNotFitException();
        }

        var there = string.Join(",", (await foyer.AllAsync(ct)).Everyone.Select(p => p.Id));
        var counts = await KeepAsync(tables, copy, ct);
        await EmptyAsync(tables, ct);
        try
        {
            foreach (var table in tables.Where(kept.ContainsKey))
            {
                var columns = string.Join(", ", kept[table].Keys.Select(Quoted));
                var source = old ? $"{Quoted(SchemaOf(from))}.{Quoted(table)}" : Rows(from, table);
                // The ids that count up go back as they were. What counts them has only gone on since, so none is given out twice.
                var put = await RunAsync($"INSERT INTO {Quoted(table)} ({Home}, {columns}) OVERRIDING SYSTEM VALUE SELECT '{CurrentHome.Id}', {string.Join(", ", kept[table].Keys.Select(c => Back(table, c, there)))} FROM {source} AS was", ct);
                if (put != (old ? await CountAsync(source, ct) : list[table].Rows)) throw new InvalidOperationException("Not every row went back.");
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

    /// <summary>A table's kept rows, as rows of that table.</summary>
    private static string Rows(Guid copy, string table) =>
        $"(SELECT r.* FROM kept_rows k CROSS JOIN LATERAL jsonb_populate_record(NULL::{Quoted(table)}, k.row) r WHERE k.household_id = '{CurrentHome.Id}' AND k.copy_id = '{copy}' AND k.table_name = '{table}')";

    /// <summary>A column as it goes back: as it was, but that someone who has left Foyer since is nobody there.</summary>
    /// <param name="table">Whose it is.</param>
    /// <param name="column">Its name.</param>
    /// <param name="there">Who there is in Foyer.</param>
    private static string Back(string table, string column, string there) => (table, column) is (People, HomePerson) ? $"CASE WHEN was.{HomePerson} = ANY ('{{{there}}}'::uuid[]) THEN was.{HomePerson} END" : $"was.{Quoted(column)}";

    /// <summary>Deletes a copy for good.</summary>
    public async Task DropAsync(Guid copy, CancellationToken ct)
    {
        await db.KeptRows.Where(r => r.CopyId == copy).ExecuteDeleteAsync(ct);
        await db.KeptTables.Where(t => t.CopyId == copy).ExecuteDeleteAsync(ct);
        // One that a version before made.
        await RunAsync($"DROP SCHEMA IF EXISTS {Quoted(SchemaOf(copy))} CASCADE", ct);
    }

    /// <summary>What's left of copies that are gone, as the version before marks one past its days without knowing of its rows.</summary>
    public async Task DropLeftAsync(CancellationToken ct)
    {
        await db.KeptRows.Where(r => !db.StartAgains.Any(s => s.Id == r.CopyId && s.GoneAt == null)).ExecuteDeleteAsync(ct);
        await db.KeptTables.Where(t => !db.StartAgains.Any(s => s.Id == t.CopyId && s.GoneAt == null)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Whether a copy that's kept has somebody's money: then they're still somebody here.</summary>
    internal static Task<bool> HaveAsync(ProsperaDbContext db, Guid person, CancellationToken ct) => Of(db, person).AnyAsync(ct);

    /// <summary>Whoever somebody was in a copy is <paramref name="to"/> from then on.</summary>
    internal static async Task MoveAsync(ProsperaDbContext db, Guid from, Guid to, CancellationToken ct)
    {
        var rows = await Of(db, from).ToListAsync(ct);
        foreach (var row in rows)
        {
            var was = System.Text.Json.Nodes.JsonNode.Parse(row.Row)!;
            was[HomePerson] = to.ToString();
            var now = was.ToJsonString();
            await db.KeptRows.Where(r => r.CopyId == row.CopyId && r.TableName == People && r.Number == row.Number).ExecuteUpdateAsync(s => s.SetProperty(r => r.Row, now), ct);
        }
    }

    private static IQueryable<KeptRowEntity> Of(ProsperaDbContext db, Guid person)
    {
        var one = $$"""{"{{HomePerson}}": "{{person}}"}""";
        return db.KeptRows.AsNoTracking().Where(r => r.TableName == People && EF.Functions.JsonContains(r.Row, one));
    }

    private static string SchemaOf(Guid copy) => $"{Prefix}{copy:N}";

    private async Task<KeptCounts> KeepAsync(IReadOnlyList<string> tables, Guid copy, CancellationToken ct)
    {
        await HoldAsync(tables, ct);
        // People were told that an uploaded file is soon gone, so none is kept for as long as a copy is. And nobody's agreement to assistants comes back
        // without their being asked.
        await RunAsync($"UPDATE imports SET state = 'Discarded', content = NULL WHERE state = 'Draft' AND {Ours}", ct);
        await RunAsync($"UPDATE share_reports SET state = 'Discarded', content = NULL WHERE state = 'Draft' AND {Ours}", ct);
        await RunAsync($"DELETE FROM import_files WHERE {Ours}", ct);
        await RunAsync($"DELETE FROM assistant_agreements WHERE {Ours}", ct);
        // Nor does a bank feed begin again by itself: a copy has none of the keys, so putting it back asks for them.
        await RunAsync($"UPDATE feed_connections SET secret = NULL, trouble = 'KeyLost' WHERE secret IS NOT NULL AND {Ours}", ct);

        // What was on its way then has long settled once a copy is put back.
        await RunAsync($"DELETE FROM feed_pending WHERE {Ours}", ct);
        await RunAsync($"UPDATE feed_accounts SET pending_read_at = NULL WHERE pending_read_at IS NOT NULL AND {Ours}", ct);

        var columns = await ColumnsAsync(null, ct);
        var rows = new Dictionary<string, long>();
        foreach (var table in tables.Append(Migrations))
        {
            // The list of migrations is the installation's, and the one table here without a home.
            var of = table == Migrations ? "" : $" WHERE {Ours}";
            rows[table] = await RunAsync(
                $"INSERT INTO kept_rows ({Home}, copy_id, table_name, number, row) SELECT '{CurrentHome.Id}', '{copy}', '{table}', row_number() OVER (), to_jsonb(t) - '{Home}' FROM {Quoted(table)} t{of}", ct);
            if (rows[table] != await CountAsync($"{Quoted(table)}{of}", ct)) throw new InvalidOperationException("Not every row was copied.");
            db.KeptTables.Add(new() { CopyId = copy, Name = table, Columns = [.. columns[table].Keys], Types = [.. columns[table].Values], Rows = rows[table] });
        }

        await db.SaveChangesAsync(ct);
        return new((int)rows["accounts"], (int)rows["transactions"]);
    }

    /// <summary>
    /// Keeps everybody in the home from writing, while reading goes on, and other homes write too. Whoever writes here moves on one of the home's counts (<see cref="HouseholdVersion"/>) and holds it until they've
    /// saved, so with all of them held nobody is in the middle of it, and whoever begins waits. Then every row, for whoever would change one. All at once or none of them: one that waited while it held some
    /// could wait for somebody who waits for it.
    /// </summary>
    private async Task HoldAsync(IReadOnlyList<string> tables, CancellationToken ct)
    {
        var until = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            await Held().CreateSavepointAsync("hold", ct);
            try
            {
                foreach (var table in tables.Prepend("household_version")) await RunAsync($"SELECT count(*) FROM (SELECT FROM {Quoted(table)} WHERE {Ours} FOR UPDATE NOWAIT) held", ct);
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
        foreach (var table in tables.Reverse()) await RunAsync($"DELETE FROM {Quoted(table)} WHERE {Ours}", ct);
    }

    private static string Ours => $"{Home} = '{CurrentHome.Id}'";

    /// <summary>What is only checked at the end of a transaction is checked now, while it can still be answered in words.</summary>
    private Task CheckAsync(CancellationToken ct) => RunAsync("SET CONSTRAINTS ALL IMMEDIATE", ct);

    /// <summary>The tables to copy and clear, each after those it refers to. Every one of Foyer's parts shares the database, so it first makes sure whose they are.</summary>
    private async Task<IReadOnlyList<string>> TablesAsync(CancellationToken ct)
    {
        if ((await ReadAsync("SELECT coalesce(current_schema()::text, ''), '', ''", ct))[0].Item1 != ProsperaModule.Id) throw new InvalidOperationException("This connection isn't on Prospera's own tables.");
        // Clearing could take another part's rows with it, or be stopped half way by them. Whom Prospera's people are in Foyer is the one thing it points at elsewhere, and that does neither.
        var across = await ReadAsync(
            $"""
            SELECT c.conname::text, '', '' FROM pg_constraint c JOIN pg_class a ON a.oid = c.conrelid JOIN pg_class b ON b.oid = c.confrelid
            WHERE c.contype = 'f' AND (a.relnamespace = current_schema()::regnamespace) <> (b.relnamespace = current_schema()::regnamespace)
              AND NOT (a.oid = '{People}'::regclass AND b.oid = '{db.Model.FindEntityType(typeof(HomePersonRow))!.GetSchemaQualifiedTableName()}'::regclass)
            """, ct);
        if (across.Count > 0) throw new InvalidOperationException("A table of another part refers to one of Prospera's, or the other way round.");

        var left = (await ReadAsync("SELECT relname::text, '', '' FROM pg_class WHERE relkind IN ('r', 'p') AND NOT relispartition AND relnamespace = current_schema()::regnamespace", ct))
            .Select(r => r.Item1).Except(LeftAlone).Order(StringComparer.Ordinal).ToList();
        var refers = (await ReadAsync(
            """
            SELECT a.relname::text, b.relname::text, '' FROM pg_constraint c JOIN pg_class a ON a.oid = c.conrelid JOIN pg_class b ON b.oid = c.confrelid
            WHERE c.contype = 'f' AND a.oid <> b.oid AND a.relnamespace = current_schema()::regnamespace AND b.relnamespace = a.relnamespace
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
            WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = '' AND a.attname <> '{Home}' AND n.nspname = {(schema is null ? "current_schema()" : $"'{schema}'")}
            """, ct)).GroupBy(r => r.Item1).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Item2, r => r.Item3));

    /// <summary>The same type, or one that holds every value of it. A text that is too long now is found when it goes in.</summary>
    private static bool Fits(string was, string now) =>
        was == now || (was, now) is ("smallint", "integer" or "bigint") or ("integer", "bigint") or ("character varying", "text");

    private async Task<List<string>> MigrationsAsync(string table, CancellationToken ct) =>
        [.. (await ReadAsync($"SELECT \"MigrationId\"::text, '', '' FROM {table} AS list", ct)).Select(r => r.Item1)];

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
