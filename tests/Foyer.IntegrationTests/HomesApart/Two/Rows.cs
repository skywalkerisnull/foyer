using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Foyer.IntegrationTests.HomesApart;

/// <param name="Type">PostgreSQL's word for it, with its length.</param>
/// <param name="Check">What the checks it's in say.</param>
public sealed record Column(string Name, string Type, bool Needed, bool Made, string Check)
{
    public bool IsText => Type is "text" or "text[]" || Type.StartsWith("character", StringComparison.Ordinal);
    public int Longest => int.TryParse(Type.Split('(').ElementAtOrDefault(1)?.TrimEnd(')'), out var n) ? n : 10_000;
}

/// <summary>Every table with something of a home's in it, what's in it, and the same again for another home: all by PostgreSQL's own catalogue, so a new table or column is in it too.</summary>
public sealed partial class Rows(NpgsqlDataSource data, Catalogue catalogue, IReadOnlyDictionary<string, Column[]> columns)
{
    /// <summary>Where a person's own words are kept. Anywhere else the program knows the word, or looks something up by it, and another one wouldn't do.</summary>
    [GeneratedRegex("^(endpoint|name|title|notes?|description|text|words|says|place|town|summary|content|caption|label|does|holds|make|model|supplier|variety|who|product|phone|serial|tools|steps|tags|yes|no|by|problem|reference|institution|allergies|dislikes|picks|pick_group|pick_groups|group_name|size|username|used_for|ingredient|other|clinicalcomments|clothingdescription|suspectedcause|authorname|sourcelabel|createdbyname|file_name|display_name|part_name|from_note|original_text|bought_from|display_name)$|(^|_)(name|names|by|text|note|key_words|name_key|item_key|ingredient_key|whom)$|^booked_(note|phone|who)$")]
    private static partial Regex OwnWords();

    public IReadOnlyList<string> Tables { get; } = [.. catalogue.Tables.Where(catalogue.WithHome.Contains)];
    public Catalogue Catalogue => catalogue;
    public Column[] ColumnsOf(string table) => columns[table];

    public static string Quoted(string table) => string.Join('.', table.Split('.').Select(p => $"\"{p}\""));

    public static async Task<Rows> OfAsync(NpgsqlDataSource data)
    {
        var found = await Catalogue.AskAsync(data, $"""
            SELECT n.nspname || '.' || c.relname, a.attname, format_type(a.atttypid, a.atttypmod), (a.attnotnull AND d.oid IS NULL)::text, (a.attgenerated <> '')::text,
              coalesce((SELECT string_agg(pg_get_constraintdef(k.oid), ' ') FROM pg_constraint k WHERE k.contype = 'c' AND k.conrelid = c.oid AND a.attnum = ANY (k.conkey)), '')
            FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace LEFT JOIN pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
            WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped AND n.nspname IN {Found.Schemas} ORDER BY 1, a.attnum
            """);
        return new(data, await Catalogue.ReadAsync(data, Found.Schemas), found.GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.Select(f => new Column(f[1], f[2], f[3] == "true", f[4] == "true", f[5])).ToArray()));
    }

    public async Task<List<JsonObject>> ReadAsync(string table, Guid home, int most = int.MaxValue)
    {
        // By when it came in, so that the first are the same each time.
        var rows = await Catalogue.AskAsync(data, $"SELECT to_jsonb(t)::text FROM {Quoted(table)} t WHERE {Catalogue.Home} = '{home}' ORDER BY ctid LIMIT {most}");
        return [.. rows.Select(r => JsonNode.Parse(r[0])!.AsObject())];
    }

    /// <summary>The whole numbers that are somebody's id, the same as if they were uuids: a key without the home in it, and what points at one.</summary>
    public IReadOnlySet<string> Numbers { get; } = NumbersOf(catalogue, columns);

    private static HashSet<string> NumbersOf(Catalogue catalogue, IReadOnlyDictionary<string, Column[]> columns)
    {
        bool IsNumber(string table, string column) => columns[table].First(c => c.Name == column).Type is "integer" or "bigint";
        // Those without a home in them are the database's to count.
        var found = catalogue.Uniques.Where(u => u.Columns is [var one] && catalogue.WithHome.Contains(u.Table) && IsNumber(u.Table, one) && !catalogue.Fixed.Any(f => f.Table == u.Table)).Select(u => $"{u.Table}.{u.Columns[0]}").ToHashSet();
        for (var before = 0; before < found.Count;)
        {
            before = found.Count;
            foreach (var p in catalogue.Points)
                foreach (var (from, to) in p.Columns.Zip(p.AtColumns).Where(c => found.Contains($"{p.At}.{c.Second}"))) found.Add($"{p.Table}.{from}");
        }

        return found;
    }

    /// <summary>What another home has: everything the first has, under ids of its own, with much by the same name and the rest marked.</summary>
    /// <param name="same">Ids that are the same in every home.</param>
    /// <returns>The tables of which the other home got no row that could be told.</returns>
    public async Task<List<string>> PlantAsync(Guid first, Guid other, IReadOnlySet<string> same, CancellationToken ct)
    {
        List<string> untold = [], refused = [];
        await using var connection = await data.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        async Task DoAsync(string sql, string? rows = null)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            if (rows is not null) command.Parameters.Add(new() { Value = rows, NpgsqlDbType = NpgsqlDbType.Jsonb });
            await command.ExecuteNonQueryAsync(ct);
        }

        // Nothing's pointed at is checked, as all of it comes, and no trigger takes it for a change somebody made.
        await DoAsync("SET LOCAL session_replication_role = replica");
        foreach (var table in Tables)
        {
            var own = await ReadAsync(table, first);
            var numbers = ColumnsOf(table).Where(c => Numbers.Contains($"{table}.{c.Name}")).Select(c => c.Name).ToList();
            var words = ColumnsOf(table).Where(c => c.IsText && c.Check.Length == 0 && OwnWords().IsMatch(c.Name.ToLowerInvariant())).ToList();
            foreach (var row in own)
            {
                foreach (var number in numbers) if (row[number] is { } n) row[number] = long.Parse(Theirs.IdOf(n.ToJsonString()), CultureInfo.InvariantCulture);
                foreach (var word in words)
                {
                    if (row[word.Name] is JsonArray many) row[word.Name] = new JsonArray([.. many.Select(m => m is null ? null : (JsonNode)Theirs.Words(m.GetValue<string>(), word.Longest))]);
                    else if (row[word.Name] is { } one) row[word.Name] = Theirs.Words(one.GetValue<string>(), word.Longest);
                }
            }

            var rows = Theirs.In(JsonSerializer.Serialize(own), same).Replace(Theirs.IdOf(first.ToString()), other.ToString(), StringComparison.OrdinalIgnoreCase).Replace(first.ToString(), other.ToString(), StringComparison.OrdinalIgnoreCase);
            if (!Theirs.FoundIn(rows).Any()) untold.Add(table);
            var into = string.Join(", ", ColumnsOf(table).Where(c => !c.Made).Select(c => $"\"{c.Name}\""));
            await DoAsync($"DELETE FROM {Quoted(table)} WHERE {Catalogue.Home} = '{other}'");
            await transaction.SaveAsync("one", ct);
            try
            {
                await DoAsync($"INSERT INTO {Quoted(table)} ({into}) OVERRIDING SYSTEM VALUE SELECT {into} FROM jsonb_populate_recordset(NULL::{Quoted(table)}, $1)", rows);
            }
            catch (PostgresException ex)
            {
                refused.Add($"{table}: {ex.MessageText}");
                await transaction.RollbackAsync("one", ct);
            }
        }

        // A file is found by a name that has its thing's id in it, and is no home's by itself.
        await using (var named = new NpgsqlCommand("SELECT name FROM home.files", connection, transaction))
        {
            var names = new List<string>();
            await using (var reader = await named.ExecuteReaderAsync(ct)) while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
            foreach (var name in names.Where(n => Theirs.In(n, same) != n)) await DoAsync($"INSERT INTO home.files (name, type, size, bytes, kept_at) SELECT '{Theirs.In(name, same)}', type, size, bytes || '{Theirs.Mark}'::bytea, kept_at FROM home.files WHERE name = '{name}'");
        }

        if (refused.Count > 0) throw new InvalidOperationException("The other home couldn't have what the first has:\n" + string.Join('\n', refused));
        await transaction.CommitAsync(ct);
        return untold;
    }

    /// <summary>A row in every table that hasn't one, pointing at what's there. Each column has what its type takes, or what's said of it here.</summary>
    /// <returns>What couldn't be given one, and why.</returns>
    public async Task<List<string>> FillAsync(Guid home, IReadOnlyDictionary<string, string> said, CancellationToken ct)
    {
        var empty = new List<string>();
        foreach (var table in Tables) if ((await ReadAsync(table, home, 1)).Count == 0) empty.Add(table);
        Dictionary<string, string> refused = [];
        // What another points at goes first: those that can't be yet are tried again once others are there.
        for (var before = int.MaxValue; empty.Count > 0 && empty.Count < before;)
        {
            before = empty.Count;
            foreach (var table in empty.ToList())
            {
                string why = "";
                // As full as it can be, and failing that as bare.
                foreach (var bare in (bool[])[false, true])
                {
                    if (await TryAsync(table, home, bare, said, ct) is not { } no)
                    {
                        empty.Remove(table);
                        break;
                    }

                    why += (why.Length == 0 ? "" : " / ") + no;
                }

                refused[table] = why;
            }
        }

        // What's counted goes on from the highest there is.
        foreach (var table in Tables)
            foreach (var c in ColumnsOf(table).Where(c => c.Type is "integer" or "bigint"))
            {
                await using var counted = data.CreateCommand($"SELECT setval(s, greatest((SELECT max(\"{c.Name}\") FROM {Quoted(table)}), 1)) FROM pg_get_serial_sequence('{Quoted(table)}', '{c.Name}') s WHERE s IS NOT NULL");
                await counted.ExecuteNonQueryAsync(ct);
            }

        return [.. empty.Select(t => $"{t}: {refused[t]}")];
    }

    private async Task<string?> TryAsync(string table, Guid home, bool bare, IReadOnlyDictionary<string, string> said, CancellationToken ct)
    {
        Dictionary<string, string> values = new() { [Catalogue.Home] = $"'{home}'" };
        foreach (var point in catalogue.Points.Where(p => p.Table == table && p.Columns.Contains(Catalogue.Home) && p.Columns.Length > 1))
        {
            var own = point.Columns.Where(c => c != Catalogue.Home).ToList();
            if (own.All(values.ContainsKey) || own.Any(c => said.ContainsKey($"{table}.{c}")) || (bare && own.All(c => !ColumnsOf(table).First(x => x.Name == c).Needed))) continue;
            // Two that point at the same table are about two different rows, when there are two.
            var nth = catalogue.Points.Where(p => p.Table == table && p.At == point.At && p.Columns.Length == point.Columns.Length).Select(p => string.Join(',', p.Columns)).Distinct().ToList().IndexOf(string.Join(',', point.Columns));
            foreach (var (c, at) in point.Columns.Zip(point.AtColumns).Where(c => c.First != Catalogue.Home))
                values[c] = $"(SELECT \"{at}\" FROM (SELECT \"{at}\", row_number() OVER (ORDER BY ctid) AS n FROM {Quoted(point.At)} WHERE {Catalogue.Home} = '{home}') f ORDER BY n = {nth + 1} DESC, n LIMIT 1)";
        }

        foreach (var c in ColumnsOf(table).Where(c => !c.Made && !values.ContainsKey(c.Name)))
        {
            if (said.TryGetValue($"{table}.{c.Name}", out var word) || (said.TryGetValue(c.Name, out word) && (c.IsText || !word.StartsWith('\'')))) values[c.Name] = word;
            else if (c.Needed || (!bare && c.IsText)) values[c.Name] = Any(table, c);
        }

        try
        {
            await using var insert = data.CreateCommand($"INSERT INTO {Quoted(table)} ({string.Join(", ", values.Keys.Select(k => $"\"{k}\""))}) OVERRIDING SYSTEM VALUE VALUES ({string.Join(", ", values.Values)})");
            await insert.ExecuteNonQueryAsync(ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return $"{ex.MessageText} {ex.ConstraintName}";
        }
    }

    private static string Any(string table, Column c)
    {
        // One of the words a check lists.
        if (c.IsText && Regex.Match(c.Check, $@"\(?\(?""?{Regex.Escape(c.Name)}""?\)?(::text)? = (ANY \(+(ARRAY\[)?)?'([^']+)'") is { Success: true } one) return $"'{one.Groups[4].Value}'";
        var type = c.Type.Split('(')[0];
        return type switch
        {
            "uuid" => "gen_random_uuid()", "boolean" => "false", "smallint" or "integer" or "bigint" or "numeric" or "double precision" or "real" => "1",
            "date" => "current_date", "interval" => "'1 hour'", "bytea" => "'\\x01'", "jsonb" => "'{}'", "time without time zone" => "'17:30'", "smallint[]" or "text[]" or "date[]" or "integer[]" => "'{}'",
            _ when type.StartsWith("timestamp", StringComparison.Ordinal) => "now()",
            _ when c.IsText => $"left('Made-up {table.Split('.')[1].Replace('_', ' ')}', {c.Longest})",
            _ => "NULL",
        };
    }
}
