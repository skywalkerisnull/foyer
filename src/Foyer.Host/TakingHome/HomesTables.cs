using System.Data;
using System.Data.Common;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Foyer.Host.TakingHome;

/// <summary>A table as it went into the copy.</summary>
internal sealed record TakenTable(string Name, long Rows);

/// <param name="Columns">Empty when it's the whole of the table, or the rows that aren't the home's.</param>
/// <param name="IsElsewhere">It isn't a table, and is called what people call it.</param>
internal sealed record NotTaken(string Table, IReadOnlyList<string> Columns, string Why, bool IsElsewhere = false);

/// <summary>What of one part is in the copy. It's the last thing written of it, so a part without one didn't finish.</summary>
/// <param name="Missing">Files its records name that weren't where files are kept.</param>
internal sealed record TakenPart(string Part, IReadOnlyList<TakenTable> Tables, IReadOnlyList<NotTaken> KeptBack, int Files, IReadOnlyList<string> Missing)
{
    public const string Page = "part.json";

    /// <summary>For people to read too, so words are left as they are.</summary>
    public static readonly JsonSerializerOptions Plain = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

/// <summary>
/// Writes one part's tables and files of the home this is done for (ADR-0028, section 11). Which tables are the home's is asked of the part's own model, never of a list: every table is, but for those its context says
/// are the installation's. What's left out is said by the part (<see cref="KeptBack"/>), and told of in the copy.
/// </summary>
internal static class HomesTables
{
    public const string Tables = "tables", Files = "files", Documents = "documents";
    /// <summary>A long table, or one that waits on a slow reader, isn't cut off.</summary>
    private const int Patience = 600;

    /// <summary>The home's tables of a context, by its model. A part may know another's too, such as who the people are: that's the other's to give.</summary>
    /// <returns>Each with whether the home is in it yet.</returns>
    public static IReadOnlyList<(ITable Table, bool IsKeptApart)> Of(PartDbContext db, string schema)
    {
        List<(ITable, bool)> tables = [];
        foreach (var table in db.Model.GetRelationalModel().Tables.Where(t => t.Schema is null || t.Schema == schema).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            // One that's owned is in its owner's table, or in its owner's home.
            var roots = table.EntityTypeMappings.Select(m => Root((IEntityType)m.TypeBase)).Distinct().ToList();
            if (roots.Any(r => r.IsKeptApart())) tables.Add((table, true));
            else if (!roots.All(r => db.Installations.ContainsKey(r.ClrType))) tables.Add((table, false));
        }

        return tables;
    }

    private static IEntityType Root(IEntityType type) => type.FindOwnership() is { } owned ? Root(owned.PrincipalEntityType) : type.GetRootType();

    /// <param name="back">What the part leaves out.</param>
    /// <param name="files">Where its files are, and which there should be; null when it keeps none.</param>
    /// <param name="into">It can't be sought in when it's on its way to another container.</param>
    public static async Task WriteAsync(string part, string schema, PartDbContext db, IReadOnlyList<KeptBack> back, IReadOnlyList<(IFiles Files, IFilesInUse InUse)> files, Stream into, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(into, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct);
        List<TakenTable> taken = [];
        List<string> missing = [];
        var count = 0;
        // All of a part's tables as they were at one moment.
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
        {
            await using (var utc = db.CommandOfItsOwn("SET LOCAL TimeZone TO 'UTC'")) await utc.ExecuteNonQueryAsync(ct);
            var tables = Of(db, schema);
            if (tables.Any(t => !t.IsKeptApart) && await HomesAsync(db, ct) != 1)
                throw new InvalidOperationException($"{part} has tables without the home in them, and there's more than one home: a copy of one would have another's rows.");
            foreach (var (table, apart) in tables)
            {
                var without = back.Where(l => l.Table == table.Name).ToList();
                if (without.Any(l => l is { Columns.Length: 0, Where: null })) continue;
                var columns = table.Columns.Select(c => c.Name).Where(c => c != HomesApart.Column && c != "xmin" && !without.Any(l => l.Columns.Contains(c))).ToList();
                var from = $"FROM {Name(table.Schema ?? schema)}.{Name(table.Name)} t WHERE {(apart ? $"t.{Name(HomesApart.Column)} = '{CurrentHome.Id:D}'" : "true")}{string.Concat(without.Where(l => l.Where is not null).Select(l => $" AND NOT ({l.Where})"))}";
                var key = table.PrimaryKey?.Columns.Select(c => c.Name).Where(c => c != HomesApart.Column).ToList() is { Count: > 0 } said ? said : columns;
                var (names, rows) = await TableAsync(db, zip, table, columns, key, from, ct);
                taken.Add(new(table.Name, rows));
                count += names;
            }

            foreach (var (kept, inUse) in files)
            {
                foreach (var name in (await inUse.NamesAsync(ct)).Order(StringComparer.Ordinal))
                {
                    await using var file = await kept.OpenAsync(name, ct);
                    if (file is null)
                    {
                        missing.Add(name);
                        continue;
                    }

                    await using var entry = await Entry(zip, $"{Files}/{name}", CompressionLevel.NoCompression).OpenAsync(ct);
                    await file.Content.CopyToAsync(entry, ct);
                    count++;
                }
            }
        }

        var about = new TakenPart(part, taken, [.. back.Select(l => new NotTaken(l.Table, l.Columns, l.Why, l.IsElsewhere))], count, missing);
        await using var page = await Entry(zip, TakenPart.Page).OpenAsync(ct);
        await JsonSerializer.SerializeAsync(page, about, TakenPart.Plain, ct);
    }

    private static async Task<int> HomesAsync(PartDbContext db, CancellationToken ct)
    {
        await using var ask = db.CommandOfItsOwn($"SELECT count(*)::int FROM {HomeDbContext.Schema}.households");
        return (int)(await ask.ExecuteScalarAsync(ct))!;
    }

    private static async Task<(int Files, long Rows)> TableAsync(PartDbContext db, ZipArchive zip, ITable table, List<string> columns, List<string> key, string from, CancellationToken ct)
    {
        var order = string.Join(", ", key.Select(k => "t." + Name(k)));
        var which = $"concat_ws('-', {string.Join(", ", key.Select(k => $"t.{Name(k)}::text"))})";
        // What's kept in a row as bytes is a document: it goes in as a file, and the row says what the file is called.
        var documents = columns.Where(c => table.FindColumn(c)!.StoreType == "bytea").ToList();
        var words = columns.Except(documents).ToList();
        Dictionary<(string Row, string Column), string> called = [];
        foreach (var column in documents)
        {
            await using var ask = Ask(db, $"SELECT {which}, t.{Name(column)} {from} AND t.{Name(column)} IS NOT NULL ORDER BY {order}");
            await using var read = await ask.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
            while (await read.ReadAsync(ct))
            {
                var row = read.GetString(0);
                await using var bytes = read.GetStream(1);
                var start = new byte[12];
                var had = await bytes.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct);
                var name = $"{Documents}/{table.Name}/{Tidy(row)}{(documents.Count > 1 ? "-" + column : "")}{Kind(start.AsSpan(0, had))}";
                called[(row, column)] = name;
                await using var entry = await Entry(zip, name, CompressionLevel.NoCompression).OpenAsync(ct);
                await entry.WriteAsync(start.AsMemory(0, had), ct);
                await bytes.CopyToAsync(entry, ct);
            }
        }

        var rows = 0L;
        // Closed by itself: the writer would close it while a thread waits, which a connection doesn't allow.
        await using var into = await Entry(zip, $"{Tables}/{table.Name}.json").OpenAsync(ct);
        await using var page = new StreamWriter(into, new UTF8Encoding(false), leaveOpen: true);
        await page.WriteAsync("[");
        await using (var ask = Ask(db, $"SELECT to_json(r)::text, {which} FROM (SELECT t.* {from}) t CROSS JOIN LATERAL (SELECT {string.Join(", ", words.Select(c => "t." + Name(c)))}) r ORDER BY {order}"))
        await using (var read = await ask.ExecuteReaderAsync(ct))
        {
            while (await read.ReadAsync(ct))
            {
                var (row, id) = (read.GetString(0), documents.Count == 0 ? "" : read.GetString(1));
                await page.WriteAsync(rows++ == 0 ? "\n" : ",\n");
                await page.WriteAsync(documents.Count == 0 ? row : $"{row[..^1]}{string.Concat(documents.Select(d => $",{JsonSerializer.Serialize(d)}:{JsonSerializer.Serialize(called.GetValueOrDefault((id, d)))}"))}}}");
            }
        }

        await page.WriteAsync(rows == 0 ? "]\n" : "\n]\n");
        return (called.Count, rows);
    }

    private static DbCommand Ask(PartDbContext db, string sql)
    {
        var command = db.CommandOfItsOwn(sql);
        command.CommandTimeout = Patience;
        return command;
    }

    private static ZipArchiveEntry Entry(ZipArchive zip, string name, CompressionLevel how = CompressionLevel.Fastest) => zip.CreateEntry(name, how);

    /// <summary>Every name is from a model of ours.</summary>
    private static string Name(string of) => "\"" + of.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>A row's key as a file may be called on any computer. Keys of documents are ids and numbers, which this leaves as they are.</summary>
    private static string Tidy(string key) => string.Concat(key.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_'));

    /// <summary>What a document is by how it begins, so that it opens when it's pressed. Nothing when it isn't known.</summary>
    internal static string Kind(ReadOnlySpan<byte> start) =>
        start.StartsWith("%PDF"u8) ? ".pdf"
        : start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
        : start.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? ".png"
        : start.Length >= 12 && start.StartsWith("RIFF"u8) && start[8..12].SequenceEqual("WEBP"u8) ? ".webp"
        : "";
}
