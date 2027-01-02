using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <param name="Gone">What happens when the other row goes: PostgreSQL's letter, "n" for set to nothing.</param>
/// <param name="ClearsSome">Whether "set to nothing" names its columns.</param>
public sealed record Points(string Table, string Name, string[] Columns, string At, string[] AtColumns, string Gone, bool ClearsSome);

/// <param name="HasId">Whether a column of it is somebody's id (a uuid, a number the database counts, or what points at one), so that two homes can't meet there.</param>
public sealed record Unique(string Table, string Name, string[] Columns, bool IsKey, string Text, string Where, bool HasId);

/// <summary>What PostgreSQL itself says of the tables, and the rule for one that's kept apart (ADR-0028, section 3).</summary>
public sealed record Catalogue(IReadOnlyList<string> Tables, IReadOnlySet<string> WithHome, IReadOnlyList<Points> Points, IReadOnlyList<Unique> Uniques)
{
    public const string Home = "household_id";

    /// <param name="schemas">As SQL has a list: <c>('home','mise')</c>.</param>
    public static async Task<Catalogue> ReadAsync(NpgsqlDataSource data, string schemas)
    {
        var tables = await AskAsync(data, $"SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('r','p') AND n.nspname IN {schemas} ORDER BY 1");
        var with = await AskAsync(data, $"""
            SELECT n.nspname || '.' || c.relname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r','p') AND a.attname = '{Home}' AND a.attnotnull AND a.atttypid = 'uuid'::regtype AND n.nspname IN {schemas}
            """);
        var points = await AskAsync(data, $"""
            SELECT n.nspname || '.' || c.relname, con.conname,
              (SELECT string_agg(a.attname, ',' ORDER BY k.i) FROM unnest(con.conkey) WITH ORDINALITY k(n, i) JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.n), pn.nspname || '.' || p.relname,
              (SELECT string_agg(a.attname, ',' ORDER BY k.i) FROM unnest(con.confkey) WITH ORDINALITY k(n, i) JOIN pg_attribute a ON a.attrelid = con.confrelid AND a.attnum = k.n), con.confdeltype::text, (con.confdelsetcols IS NOT NULL)::text
            FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_class p ON p.oid = con.confrelid JOIN pg_namespace pn ON pn.oid = p.relnamespace
            WHERE con.contype = 'f' AND n.nspname IN {schemas} ORDER BY 1, 2
            """);
        // An id that may be missing doesn't help where two missing ones count as the same (NULLS NOT DISTINCT).
        var uniques = await AskAsync(data, $"""
            SELECT n.nspname || '.' || c.relname, ic.relname, coalesce((SELECT string_agg(a.attname, ',' ORDER BY k.i) FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(n, i) JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.n), ''),
              i.indisprimary::text, pg_get_indexdef(i.indexrelid), coalesce(pg_get_expr(i.indpred, i.indrelid), ''),
              (i.indexprs IS NULL AND EXISTS (SELECT 1 FROM unnest(i.indkey::int2[]) k JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k
                WHERE a.attname <> '{Home}' AND (a.attnotnull OR NOT i.indnullsnotdistinct) AND (a.atttypid = 'uuid'::regtype OR a.attidentity <> ''
                  OR EXISTS (SELECT 1 FROM pg_constraint f JOIN pg_attribute fa ON fa.attrelid = f.confrelid AND fa.attnum = ANY (f.confkey) WHERE f.contype = 'f' AND f.conrelid = c.oid AND a.attnum = ANY (f.conkey) AND fa.attidentity <> ''))))::text
            FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE i.indisunique AND n.nspname IN {schemas} ORDER BY 1, 2
            """);
        return new([.. tables.Select(t => t[0])], with.Select(t => t[0]).ToHashSet(),
            [.. points.Select(p => new Points(p[0], p[1], p[2].Split(','), p[3], p[4].Split(','), p[5], p[6] == "true"))], [.. uniques.Select(u => new Unique(u[0], u[1], u[2].Split(','), u[3] == "true", u[4], u[5], u[6] == "true"))]);
    }

    /// <summary>What a table of a home's still lacks to be kept apart. Nothing when it is.</summary>
    /// <param name="installations">Tables above homes, which it may point at without one.</param>
    public IEnumerable<string> Lacks(string table, IReadOnlySet<string> installations)
    {
        if (!WithHome.Contains(table)) yield return $"{table} has no {Home}, or one that may be empty";
        foreach (var p in Points.Where(p => p.Table == table && !installations.Contains(p.At)))
        {
            var at = Array.IndexOf(p.Columns, Home);
            if (at < 0 || p.AtColumns[at] != Home) yield return $"{table}.{p.Name} points at another home's row: PostgreSQL checks it without asking a policy";
            else if (p is { Gone: "n" or "d", ClearsSome: false }) yield return $"{table}.{p.Name} would clear the home too: \"set null\" has to name its one column";
        }

        foreach (var u in Uniques.Where(u => u.Table == table && !u.HasId && !u.Columns.Contains(Home))) yield return $"{table}.{u.Name} would let only one home have it";
    }

    public static async Task<List<string[]>> AskAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();
        while (await reader.ReadAsync()) rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "" : reader.GetValue(i).ToString()!)]);
        return rows;
    }
}
