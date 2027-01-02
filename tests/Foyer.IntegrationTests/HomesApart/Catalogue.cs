using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <param name="Gone">What happens when the other row goes: PostgreSQL's letter, "n" for set to nothing.</param>
/// <param name="ClearsSome">Whether "set to nothing" names its columns.</param>
public sealed record Points(string Table, string Name, string[] Columns, string At, string[] AtColumns, string Gone, bool ClearsSome);

/// <param name="HasId">Whether a column of it is somebody's id (a number the database counts, a uuid that's its table's whole key, or what points at either), so that two homes can't meet there. Any other uuid may be one that a phone or a file brought. One that's always the same is nobody's (<see cref="Fixed"/>).</param>
public sealed record Unique(string Table, string Name, string[] Columns, bool IsKey, string Text, string Where, bool HasId);

/// <summary>A key that's the same in every home, such as of a table with one row: a check says what it is, or it's that unless something else is said. A second home couldn't have its row.</summary>
public sealed record Fixed(string Table, string Column, string By);

/// <summary>What PostgreSQL itself says of the tables, and the rule for one that's kept apart (ADR-0028, section 3).</summary>
public sealed record Catalogue(IReadOnlyList<string> Tables, IReadOnlySet<string> WithHome, IReadOnlyList<Points> Points, IReadOnlyList<Unique> Uniques, IReadOnlyList<Fixed> Fixed)
{
    public const string Home = "household_id";

    /// <summary>For a column "a" of a table "c": what holds it to a value that's written out, be it only for some rows, one of a few, or beside something else the check says. Two ids compared with each other have none written out.</summary>
    private static string PinnedOf(string table, string name, string number) => $$"""
        SELECT pg_get_constraintdef(k.oid) AS by FROM pg_constraint k WHERE k.contype = 'c' AND k.conrelid = {{table}} AND {{number}} = ANY (k.conkey) AND pg_get_constraintdef(k.oid) ~ ('\(' || quote_ident({{name}}) || ' = [^=]*(''|\m[0-9])|(''[^'']*''(::\w+)?|\m[0-9]+) = ' || quote_ident({{name}}) || '\M')
        UNION ALL SELECT 'DEFAULT ' || pg_get_expr(d.adbin, d.adrelid) FROM pg_attrdef d WHERE d.adrelid = {{table}} AND d.adnum = {{number}} AND pg_get_expr(d.adbin, d.adrelid) ~ '^(''[^'']*''::|[0-9]+$)'
        """;

    private static readonly string Pinned = PinnedOf("c.oid", "a.attname", "a.attnum");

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
                WHERE a.attname <> '{Home}' AND (a.attnotnull OR NOT i.indnullsnotdistinct) AND NOT EXISTS ({Pinned}) AND (a.attidentity <> ''
                  OR (a.atttypid = 'uuid'::regtype AND EXISTS (SELECT 1 FROM pg_constraint o WHERE o.contype = 'p' AND o.conrelid = c.oid AND o.conkey = ARRAY[a.attnum]))
                  OR EXISTS (SELECT 1 FROM pg_constraint f JOIN pg_attribute fa ON fa.attrelid = f.confrelid AND fa.attnum = f.confkey[array_position(f.conkey, a.attnum)]
                    WHERE f.contype = 'f' AND f.conrelid = c.oid AND (fa.atttypid = 'uuid'::regtype OR fa.attidentity <> '') AND NOT EXISTS ({PinnedOf("fa.attrelid", "fa.attname", "fa.attnum")})))))::text
            FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_class ic ON ic.oid = i.indexrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE i.indisunique AND n.nspname IN {schemas} ORDER BY 1, 2
            """);
        // One with the home in its key may have the rest fixed: each home has its own. So may one with somebody's id beside it, as no two homes have that the same: what sort a row is of is often one of a few.
        var pinned = await AskAsync(data, $"""
            SELECT n.nspname || '.' || c.relname, a.attname, p.by FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = ANY (i.indkey::int2[])
            CROSS JOIN LATERAL ({Pinned}) p WHERE i.indisprimary AND n.nspname IN {schemas}
              AND NOT EXISTS (SELECT 1 FROM pg_attribute h WHERE h.attrelid = c.oid AND h.attnum = ANY (i.indkey::int2[]) AND h.attname = '{Home}')
              AND NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attnum = ANY (i.indkey::int2[]) AND (a.atttypid = 'uuid'::regtype OR a.attidentity <> '') AND NOT EXISTS ({Pinned})) ORDER BY 1, 2, 3
            """);
        return new([.. tables.Select(t => t[0])], with.Select(t => t[0]).ToHashSet(),
            [.. points.Select(p => new Points(p[0], p[1], p[2].Split(','), p[3], p[4].Split(','), p[5], p[6] == "true"))], [.. uniques.Select(u => new Unique(u[0], u[1], u[2].Split(','), u[3] == "true", u[4], u[5], u[6] == "true"))], [.. pinned.Select(f => new Fixed(f[0], f[1], f[2]))]);
    }

    /// <summary>
    /// What a table of a home's still lacks before a policy can keep it apart: the home, and each key and index with the home in it. An old one that's still beside its new one isn't lacking, as the
    /// version before needs it (<see cref="OldBeside"/>).
    /// </summary>
    /// <param name="installations">Tables above homes, which it may point at without one.</param>
    public IEnumerable<string> Lacks(string table, IReadOnlySet<string> installations)
    {
        if (!WithHome.Contains(table)) yield return $"{table} has no {Home}, or one that may be empty";
        foreach (var p in Points.Where(p => p.Table == table && !installations.Contains(p.At) && !IsReplaced(p)))
        {
            var at = Array.IndexOf(p.Columns, Home);
            if (at < 0 || p.AtColumns[at] != Home) yield return $"{table}.{p.Name} points at another home's row: PostgreSQL checks it without asking a policy";
            else if (p is { Gone: "n" or "d", ClearsSome: false }) yield return $"{table}.{p.Name} would clear the home too: \"set null\" has to name its one column";
        }

        foreach (var u in Uniques.Where(u => u.Table == table && !u.HasId && !u.Columns.Contains(Home) && !IsReplaced(u))) yield return $"{table}.{u.Name} would let only one home have it";
    }

    /// <summary>Old keys and indexes without the home, beside new ones that say the same with it. A policy works all the same, but a second home would be refused what the first has.</summary>
    public IEnumerable<string> OldBeside(string table, IReadOnlySet<string> installations) =>
        Points.Where(p => p.Table == table && !installations.Contains(p.At) && IsReplaced(p)).Select(p => p.Name)
            .Concat(Uniques.Where(u => u.Table == table && !u.HasId && !u.Columns.Contains(Home) && IsReplaced(u)).Select(u => u.Name)).Select(name => $"{table}.{name}");

    private bool IsReplaced(Points old) => !old.Columns.Contains(Home)
        && Points.Any(p => p.Table == old.Table && p.At == old.At && p.Gone == old.Gone && Without(p.Columns, p.AtColumns) is { } pairs && pairs.SetEquals(old.Columns.Zip(old.AtColumns)));

    /// <summary>What it joins besides the home. Null when it doesn't join the home with the home.</summary>
    private static HashSet<(string, string)>? Without(string[] columns, string[] at)
    {
        var pairs = columns.Zip(at).ToHashSet();
        return pairs.Remove((Home, Home)) ? pairs : null;
    }

    /// <summary>By PostgreSQL's own words for it, so that what it's of, its condition and how it takes two missing ones all have to be the same.</summary>
    private bool IsReplaced(Unique old) => Uniques.Any(u => u.Table == old.Table && u.Columns.Contains(Home) && Of(u).Replace($"({Home}, ", "(", StringComparison.Ordinal) == Of(old));

    private static string Of(Unique index) => index.Text[index.Text.IndexOf(" USING ", StringComparison.Ordinal)..];

    public static async Task<List<string[]>> AskAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();
        while (await reader.ReadAsync()) rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "" : reader.GetValue(i).ToString()!)]);
        return rows;
    }
}
