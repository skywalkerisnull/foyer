using System.Globalization;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>
/// A row in every table that hasn't one a test can tell, with a word of its own in each column that can hold one: so a test can say of every column there is whether what's in it got somewhere. The rows needn't make
/// sense, so what the tables insist on is let go of first, and the database is of no other use after.
/// </summary>
public static class Planted
{
    /// <param name="Table">With its schema.</param>
    public sealed record Word(string Table, string Column, string Says, bool IsBytes);

    public static async Task<IReadOnlyList<Word>> InAsync(NpgsqlDataSource data, Guid home, IEnumerable<string> tables, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        await using var connection = await data.OpenConnectionAsync(ct);
        await DoAsync("SET session_replication_role = replica");
        await DoAsync("""
            DO $$ DECLARE r record; BEGIN
            FOR r IN SELECT conrelid::regclass AS of, conname FROM pg_constraint WHERE contype = 'c' AND conrelid <> 0 LOOP EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', r.of, r.conname); END LOOP; END $$
            """);
        List<Word> words = [];
        foreach (var table in tables)
        {
            List<(string Name, string Type, int Length)> columns = [];
            await using (var ask = new NpgsqlCommand("SELECT attname::text, format_type(atttypid, NULL), CASE WHEN atttypmod > 4 THEN atttypmod - 4 ELSE 1000 END FROM pg_attribute WHERE attrelid = to_regclass($1) AND attnum > 0 AND NOT attisdropped AND attidentity = '' AND attgenerated = '' ORDER BY attnum", connection))
            {
                ask.Parameters.Add(new() { Value = Quoted(table) });
                await using var read = await ask.ExecuteReaderAsync(ct);
                while (await read.ReadAsync(ct)) columns.Add((read.GetString(0), read.GetString(1), read.GetInt32(2)));
            }

            List<string> with = [];
            foreach (var (name, type, length) in columns)
            {
                if (values.TryGetValue($"{table}.{name}", out var given))
                {
                    with.Add(given);
                    continue;
                }

                var says = string.Create(CultureInfo.InvariantCulture, $"zq{words.Count:0000}");
                var (value, says2) = type switch
                {
                    "text" or "character varying" or "citext" when length >= says.Length => ($"'{says}'", true),
                    "text" or "character varying" or "character" => ("'z'", false),
                    "text[]" or "character varying[]" => ($"ARRAY['{says}']", true),
                    "bytea" => ($"convert_to('{says} and something after it', 'UTF8')", true),
                    "uuid" when name == "household_id" => ($"'{home}'", false),
                    "uuid" => ("gen_random_uuid()", false),
                    "boolean" => ("true", false),
                    "date" => ("DATE '2026-05-04'", false),
                    "time without time zone" => ("TIME '10:30'", false),
                    "interval" => ("INTERVAL '1 hour'", false),
                    "smallint" or "integer" or "bigint" => ("777", false),
                    "jsonb" or "json" => ("'{}'", false),
                    _ when type.EndsWith("[]", StringComparison.Ordinal) => ("'{}'", false),
                    _ when type.StartsWith("timestamp", StringComparison.Ordinal) => ("TIMESTAMP '2026-05-04 10:30'", false),
                    _ => ("7", false),
                };
                if (says2) words.Add(new(table, name, says, type == "bytea"));
                with.Add(value);
            }

            await DoAsync($"INSERT INTO {Quoted(table)} ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))}) VALUES ({string.Join(", ", with)})");
        }

        return words;

        async Task DoAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            try
            {
                await command.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException e)
            {
                throw new InvalidOperationException(sql, e);
            }
        }
    }

    public static string Quoted(string table) => string.Join('.', table.Split('.').Select(p => '"' + p + '"'));
}
