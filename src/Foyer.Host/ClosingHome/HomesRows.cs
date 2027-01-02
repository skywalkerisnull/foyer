using System.Data.Common;
using System.Globalization;
using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.ClosingHome;

/// <summary>
/// Deletes every row of the home this is done for from one part's tables (ADR-0028, section 11). Which tables is asked of the database itself and not of the model, so one that the model doesn't know isn't missed: every
/// table that says whose its rows are. One that doesn't, and isn't among those the part says are the installation's, stops all of it before anything has gone.
/// </summary>
internal static class HomesRows
{
    /// <summary>So that nobody waits long for a lot to be done, and one that's stopped has lost little.</summary>
    public const int Lot = 1000;
    private const int Patience = 600;

    /// <summary>Why it can't be done here; nothing when it can.</summary>
    public static Task<IReadOnlyList<string>> LookAsync(PartDbContext db, string schema, CancellationToken ct) => InOneAsync(db, () => LookInsideAsync(db, schema, ct), ct);

    private static async Task<IReadOnlyList<string>> LookInsideAsync(PartDbContext db, string schema, CancellationToken ct)
    {
        var fine = db.Installations.Keys.Select(t => db.Model.FindEntityType(t)?.GetTableName()).ToHashSet();
        var no = (await TablesAsync(db, schema, ct)).Where(t => !t.HasHome && !fine.Contains(t.Name) && !t.Name.StartsWith("__", StringComparison.Ordinal)).Select(t => t.Name).ToList();
        List<string> why = no.Count == 0 ? [] : [$"{schema} has tables that don't say whose their rows are: {string.Join(", ", no)}."];
        // Copies a part keeps in schemas beside its own have a home's rows too, and nothing there says whose.
        await using var beside = Ask(db, "SELECT count(*)::int FROM pg_namespace WHERE starts_with(nspname, @beside)", ("beside", schema + "_"));
        if ((int)(await beside.ExecuteScalarAsync(ct))! is > 0 and var copies) why.Add(string.Create(CultureInfo.InvariantCulture, $"{schema} keeps {copies} {(copies == 1 ? "copy" : "copies")} of its tables that nothing says the home of."));
        return why;
    }

    /// <summary>Those that point at others first. What's been done stays done, so it can be stopped and begun again.</summary>
    public static async Task<long> DeleteAsync(PartDbContext db, string schema, CancellationToken ct)
    {
        var order = await InOneAsync(db, async () => InOrder([.. (await TablesAsync(db, schema, ct)).Where(t => t.HasHome).Select(t => t.Name)], await PointsAsync(db, schema, ct)), ct);
        var gone = 0L;
        // A table that counts what's changed in others is written to as they're emptied. It's empty the second time.
        for (var turn = 0; turn < 3; turn++)
        {
            foreach (var together in order) gone += await EmptyAsync(db, schema, together, ct);
            if ((await LeftAsync(db, ct)).All(l => l.Schema != schema)) break;
        }

        return gone;
    }

    /// <summary>Every table of the whole database that still has a row of this home's, by the database's own list.</summary>
    public static Task<IReadOnlyList<(string Schema, string Table, long Rows)>> LeftAsync(DbContext db, CancellationToken ct) => InOneAsync(db, () => LeftInsideAsync(db, ct), ct);

    private static async Task<IReadOnlyList<(string Schema, string Table, long Rows)>> LeftInsideAsync(DbContext db, CancellationToken ct)
    {
        List<(string Schema, string Table)> tables = [];
        await using (var ask = Ask(db, $"SELECT n.nspname::text, c.relname::text {From} AND {HasHome} ORDER BY 1, 2"))
        await using (var read = await ask.ExecuteReaderAsync(ct))
            while (await read.ReadAsync(ct)) tables.Add((read.GetString(0), read.GetString(1)));
        List<(string, string, long)> left = [];
        foreach (var (schema, table) in tables)
        {
            await using var count = Ask(db, $"SELECT count(*) FROM {Name(schema)}.{Name(table)} WHERE {Ours}", ("home", CurrentHome.Id));
            if ((long)(await count.ExecuteScalarAsync(ct))! is > 0 and var rows) left.Add((schema, table, rows));
        }

        return left;
    }

    /// <summary>A table alone goes a lot at a time. Those that point at each other, or at themselves, only go together, in one.</summary>
    private static async Task<long> EmptyAsync(PartDbContext db, string schema, Together these, CancellationToken ct)
    {
        string At(string table) => $"{Name(schema)}.{Name(table)}";
        if (these.AtOnce)
        {
            var all = these.Tables.Select((t, i) => $"d{i} AS (DELETE FROM {At(t)} WHERE {Ours} RETURNING 1)");
            return await InOneAsync(db, async () =>
            {
                await using var delete = Ask(db, $"WITH {string.Join(", ", all)} SELECT {string.Join(" + ", these.Tables.Select((_, i) => $"(SELECT count(*) FROM d{i})"))}", ("home", CurrentHome.Id));
                return (long)(await delete.ExecuteScalarAsync(ct))!;
            }, ct);
        }

        var (table, gone) = (these.Tables[0], 0L);
        while (true)
        {
            var rows = await InOneAsync(db, async () =>
            {
                await using var delete = Ask(db, $"DELETE FROM {At(table)} WHERE ctid = ANY (ARRAY(SELECT ctid FROM {At(table)} WHERE {Ours} LIMIT {Lot})) AND {Ours}", ("home", CurrentHome.Id));
                return await delete.ExecuteNonQueryAsync(ct);
            }, ct);
            gone += rows;
            if (rows == 0) return gone;
        }
    }

    internal sealed record Together(IReadOnlyList<string> Tables, bool AtOnce);

    /// <summary>Each after all that point at it.</summary>
    /// <param name="points">Which points at which, by foreign keys.</param>
    internal static IReadOnlyList<Together> InOrder(IReadOnlyList<string> tables, IReadOnlyCollection<(string From, string To)> points)
    {
        var pointedAtBy = tables.ToDictionary(t => t, t => points.Where(p => p.To == t && p.From != t && tables.Contains(p.From)).Select(p => p.From).ToHashSet());
        var all = tables.ToDictionary(t => t, t => Reach(t, pointedAtBy));
        List<Together> order = [];
        var left = tables.Order(StringComparer.Ordinal).ToList();
        while (left.Count > 0)
        {
            // All that leads to it, directly or not, is gone, or leads back from it as well.
            var next = left.First(t => all[t].All(from => !left.Contains(from) || all[from].Contains(t)));
            var ring = left.Where(t => t == next || all[next].Contains(t) && all[t].Contains(next)).ToList();
            order.Add(new(ring, ring.Count > 1 || points.Contains((next, next))));
            left.RemoveAll(ring.Contains);
        }

        return order;
    }

    private static HashSet<string> Reach(string from, Dictionary<string, HashSet<string>> next)
    {
        var (seen, todo) = (new HashSet<string>(), new Stack<string>(next[from]));
        while (todo.TryPop(out var at)) if (seen.Add(at)) foreach (var further in next[at]) todo.Push(further);
        return seen;
    }

    private const string From = "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('r', 'p')";
    private const string HasHome = "EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = '" + HomesApart.Column + "' AND NOT a.attisdropped)";
    private const string Ours = HomesApart.Column + " = @home";

    private static async Task<List<(string Name, bool HasHome)>> TablesAsync(DbContext db, string schema, CancellationToken ct)
    {
        List<(string, bool)> tables = [];
        await using var ask = Ask(db, $"SELECT c.relname::text, {HasHome} {From} AND n.nspname = @schema ORDER BY 1", ("schema", schema));
        await using var read = await ask.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) tables.Add((read.GetString(0), read.GetBoolean(1)));
        return tables;
    }

    private static async Task<List<(string From, string To)>> PointsAsync(DbContext db, string schema, CancellationToken ct)
    {
        List<(string, string)> points = [];
        await using var ask = Ask(db, """
            SELECT DISTINCT c.relname::text, t.relname::text FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid JOIN pg_class t ON t.oid = k.confrelid
            WHERE k.contype = 'f' AND c.relnamespace = (SELECT oid FROM pg_namespace WHERE nspname = @schema) AND t.relnamespace = c.relnamespace
            """, ("schema", schema));
        await using var read = await ask.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct)) points.Add((read.GetString(0), read.GetString(1)));
        return points;
    }

    /// <summary>A command of one's own needs a connection that's open, and a transaction keeps it so.</summary>
    private static async Task<T> InOneAsync<T>(DbContext db, Func<Task<T>> work, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var done = await work();
        await transaction.CommitAsync(ct);
        return done;
    }

    private static DbCommand Ask(DbContext db, string sql, params (string Name, object Value)[] with)
    {
        var command = db.CommandOfItsOwn(sql);
        command.CommandTimeout = Patience;
        foreach (var (name, value) in with)
        {
            var one = command.CreateParameter();
            (one.ParameterName, one.Value) = (name, value);
            command.Parameters.Add(one);
        }

        return command;
    }

    /// <summary>Every name is from the database's own list.</summary>
    private static string Name(string of) => "\"" + of.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
