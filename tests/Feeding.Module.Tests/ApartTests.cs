using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Api;
using Feeding.Module.Tests.Api;
using Feeding.Module.Web;
using Feeding.Services;
using Foyer;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>Two homes in one database: neither finds a thing of the other's, and bringing the tables up to date loses, doubles and moves nothing.</summary>
public partial class ApartTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid Other = Guid.Parse("0b000000-0000-7000-8000-000000000002");

    /// <summary>The id of each of the other home's rows, whatever it's of, and one that nothing has.</summary>
    private const int Theirs = 5000, Nobodys = 6000;

    private static async Task<List<string>> AskAsync(string database, string sql)
    {
        await using var data = NpgsqlDataSource.Create(Containers.Plainly(database));
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        List<string> rows = [];
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetValue(0).ToString()!);
        return rows;
    }

    private static List<string> Homes()
    {
        using var db = Containers.Feeding("Host=nowhere");
        return [.. db.Model.GetEntityTypes().Where(t => t.IsKeptApart()).Select(t => t.GetTableName()!).Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>Every row of a home's tables, whole, but for the home.</summary>
    private static async Task<Dictionary<string, List<string>>> RowsAsync(string database, string where = "", string[]? but = null)
    {
        Dictionary<string, List<string>> rows = [];
        foreach (var table in Homes().Except(but ?? [])) rows[table] = await AskAsync(database, $"SELECT (to_jsonb(t) - 'household_id')::text FROM \"{table}\" t {where} ORDER BY 1");
        return rows;
    }

    private static string InventedHere => MoveTests.InventedRows.Replace("'public'", "'feeding'", StringComparison.Ordinal).Replace("public.%I", "feeding.%I", StringComparison.Ordinal);

    private const string ADose = """INSERT INTO "MedicationDoses" ("BabyId", "MedicineId", "AdministeredAt", "CreatedAt", "IsDeleted", "Notes") VALUES (1, 1, now(), now(), false, $1)""";

    /// <summary>In the version before, with rows in every table and a good many in two, while that version goes on saving doses: what it was told is saved, is there afterwards, once, and is the home's.</summary>
    [Fact]
    public async Task Every_row_is_the_homes_afterwards_and_a_dose_given_meanwhile_is_kept()
    {
        var database = await containers.EmptyDatabaseAsync();
        await Containers.HomeAsync(database);
        await using var db = Containers.Feeding(database);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(MoveTests.BeforeHomes, Ct);
        await AskAsync(database, InventedHere);
        await AskAsync(database, """
            INSERT INTO "FeedingEntries" ("BabyId", "DateTime", "IsBF", "IsEBM", "IsIF", "VitaminDAdministered", "CreatedAt", "IsDeleted", "ClientId") SELECT 1, now() - n * interval '1 minute', true, false, false, false, now(), false, gen_random_uuid() FROM generate_series(1, 60000) n;
            INSERT INTO "MedicationDoses" ("BabyId", "MedicineId", "AdministeredAt", "CreatedAt", "IsDeleted", "ClientId") SELECT 1, 1, now() - n * interval '1 minute', now(), false, gen_random_uuid() FROM generate_series(1, 20000) n;
            """);
        // Nobody's records, and made after this.
        string[] since = ["HeldFiles", "RecordsVersions"];
        var before = await RowsAsync(database, but: since);
        Assert.All(before, t => Assert.True(t.Value.Count >= 2, t.Key));

        var (given, longest, done) = (new List<string>(), TimeSpan.Zero, false);
        var giving = Task.Run(async () =>
        {
            await using var old = NpgsqlDataSource.Create(Containers.Plainly(database));
            for (var n = 0; !Volatile.Read(ref done); n++)
            {
                var (note, began) = ($"meanwhile {n}", Stopwatch.GetTimestamp());
                await using var give = old.CreateCommand(ADose);
                give.Parameters.Add(new() { Value = note });
                Assert.Equal(1, await give.ExecuteNonQueryAsync(Ct));
                given.Add(note);
                // The app holds the child first, and then saves: the other way round.
                await using (var held = await old.OpenConnectionAsync(Ct))
                await using (var both = await held.BeginTransactionAsync(Ct))
                {
                    await using (var hold = new NpgsqlCommand("SELECT \"Id\" FROM \"Babies\" WHERE \"Id\" = 1 FOR KEY SHARE", held, both)) await hold.ExecuteNonQueryAsync(Ct);
                    await using var save = new NpgsqlCommand(ADose, held, both);
                    save.Parameters.Add(new() { Value = note + " held" });
                    Assert.Equal(1, await save.ExecuteNonQueryAsync(Ct));
                    await both.CommitAsync(Ct);
                }

                given.Add(note + " held");
                if (Stopwatch.GetElapsedTime(began) is var took && took > longest) longest = took;
            }
        }, Ct);
        while (given.Count < 20 && !giving.IsCompleted) await Task.Delay(5, Ct);
        List<string> times = [];
        try
        {
            foreach (var migration in db.Database.GetMigrations().SkipWhile(m => m != MoveTests.BeforeHomes).Skip(1))
            {
                var began = Stopwatch.GetTimestamp();
                await migrator.MigrateAsync(migration, Ct);
                times.Add($"{migration} {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
            }
        }
        finally
        {
            Volatile.Write(ref done, true);
            await giving;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{string.Join(", ", times)}. {given.Count} doses meanwhile, and the longest took {longest.TotalMilliseconds:0} ms.");
        var after = await RowsAsync(database, but: since);
        Assert.Equal(before.Keys, after.Keys);
        foreach (var (table, rows) in after)
        {
            var (new_, same) = (rows.Except(before[table]).ToList(), rows.Intersect(before[table]).ToList());
            Assert.True(before[table].SequenceEqual(same), $"{table} isn't as it was.");
            if (table != "MedicationDoses") Assert.Empty(new_);
            else Assert.Equal(given.Order(StringComparer.Ordinal), new_.Select(r => (string)JsonNode.Parse(r)!["Notes"]!).Order(StringComparer.Ordinal));
            Assert.Equal(rows.Count, before[table].Count + new_.Count);
            Assert.Equal(["0"], await AskAsync(database, $"SELECT count(*) FROM \"{table}\" WHERE household_id <> '{Containers.Home}'"));
        }

        Assert.Equal(["0"], await AskAsync(database, "SELECT count(*) FROM pg_constraint WHERE connamespace = 'feeding'::regnamespace AND NOT convalidated"));

        // Back, for whoever needs to, and on again.
        await migrator.MigrateAsync(MoveTests.BeforeHomes, Ct);
        Assert.Equal(["0"], await AskAsync(database, "SELECT (SELECT count(*) FROM information_schema.columns WHERE table_schema = 'feeding' AND column_name = 'household_id') + (SELECT count(*) FROM pg_indexes WHERE schemaname = 'feeding' AND indexname LIKE '%\\_home')"));
        Assert.Equal(after, await RowsAsync(database, but: since));
        await db.Database.MigrateAsync(Ct);
        Assert.Equal(after, await RowsAsync(database, but: since));
    }

    /// <summary>A number that a page, an app or a file brings isn't the database's own: two homes may have the same. Each old index has one beside it with the home, which is what's left after step 14.</summary>
    [Fact]
    public async Task What_is_made_once_is_made_once_in_a_home()
    {
        var database = await containers.NewDatabaseAsync();
        const string Of = """SELECT tablename FROM pg_indexes WHERE schemaname = 'feeding' AND indexdef LIKE 'CREATE UNIQUE INDEX%' AND indexdef LIKE '%({0}"ClientId")' ORDER BY tablename COLLATE "C" """;
        var old = await AskAsync(database, Of.Replace("{0}", "", StringComparison.Ordinal));
        Assert.Equal(14, old.Count);
        Assert.Equal(old, await AskAsync(database, Of.Replace("{0}", "household_id, ", StringComparison.Ordinal)));

        // As it is once the old ones are gone.
        foreach (var table in old) await AskAsync(database, $"DROP INDEX \"IX_{table}_ClientId\"");
        await using var app = await FeedingApp.StartAsync(containers, database);
        var id = Guid.NewGuid();
        await TheirsAsync(app, id);
        using var api = await app.ApiAsync();
        var sent = new Feed { Breast = true, Time = Rest.Ago(1), ClientId = id.ToString() };
        var feed = await api.PostAsync<Feed>("feeds", sent);
        Assert.NotEqual(Theirs, feed.Id);
        Assert.Equal(feed.Id, (await api.PostAsync<Feed>("feeds", sent)).Id);
    }

    /// <summary>A second home beside the server's: a child, also called Wren, and a row in every table, each with that one id and a word of its own in it.</summary>
    private static async Task TheirsAsync(FeedingApp app, Guid? feed = null)
    {
        await AskAsync(app.Database, """INSERT INTO "Babies" ("Id", "Name", "Sex", "Notes", "SortOrder", "PutAway", "CreatedAt", "IsDeleted", household_id) VALUES (5000, 'Wren', '', 'theirsonly', 0, false, now(), false, '""" + Other + "')");
        // Each table's columns as they are, so a new one is filled too. What points somewhere points at 5000.
        await AskAsync(app.Database, $"""
            DO $$
            DECLARE t record; names text; vals text; done text[] := ARRAY['Babies', 'DataProtectionKeys', 'DistributedCache', 'SeedHistory', '__EFMigrationsHistory'];
            BEGIN
                WHILE EXISTS (SELECT 1 FROM pg_tables WHERE schemaname = 'feeding' AND tablename <> ALL (done)) LOOP
                    FOR t IN SELECT c.oid, c.relname FROM pg_class c WHERE c.relnamespace = 'feeding'::regnamespace AND c.relkind = 'r' AND c.relname <> ALL (done)
                        AND NOT EXISTS (SELECT 1 FROM pg_constraint f JOIN pg_class r ON r.oid = f.confrelid WHERE f.conrelid = c.oid AND f.contype = 'f' AND r.relname <> ALL (done) AND r.oid <> c.oid) LOOP
                        SELECT string_agg(quote_ident(a.attname), ','), string_agg(CASE
                            WHEN a.attname = 'household_id' THEN quote_literal('{Other}')
                            WHEN format_type(a.atttypid, NULL) = 'uuid' THEN 'gen_random_uuid()'
                            WHEN a.attname = 'Id' OR EXISTS (SELECT 1 FROM pg_constraint f WHERE f.contype = 'f' AND f.conrelid = t.oid AND a.attnum = ANY (f.conkey)) THEN '{Theirs}'
                            WHEN a.attname = 'MeasurementType' THEN quote_literal('Weight')
                            WHEN a.attname = 'Tier' THEN quote_literal('Ingredient')
                            WHEN a.attname IN ('Category') THEN quote_literal('Note')
                            WHEN a.attname = 'Role' THEN quote_literal('User')
                            WHEN a.attname = 'SourceKind' THEN quote_literal('Manual')
                            WHEN a.attname = 'Severity' THEN quote_literal('Mild')
                            WHEN a.attname = 'MealType' THEN quote_literal('Lunch')
                            WHEN a.attname = 'Status' THEN quote_literal('Completed')
                            WHEN a.attname = 'Breast' THEN quote_literal('Left')
                            WHEN a.attname = 'IsBF' OR a.attname = 'Given' THEN 'true'
                            WHEN format_type(a.atttypid, NULL) = 'boolean' THEN 'false'
                            WHEN format_type(a.atttypid, NULL) IN ('integer', 'bigint', 'numeric', 'double precision', 'real') THEN '7'
                            WHEN format_type(a.atttypid, NULL) LIKE 'timestamp%' OR format_type(a.atttypid, NULL) = 'date' THEN 'now()'
                            WHEN format_type(a.atttypid, NULL) = 'interval' THEN quote_literal('1 hour')
                            ELSE quote_literal('theirsonly') END, ',')
                        INTO names, vals FROM pg_attribute a WHERE a.attrelid = t.oid AND a.attnum > 0 AND NOT a.attisdropped AND a.attgenerated = ''
                            AND (a.attnotnull OR a.attname IN ('Notes', 'Title', 'Content', 'MealLogId'));
                        EXECUTE format('INSERT INTO feeding.%I (%s) VALUES (%s)', t.relname, names, vals);
                        done := done || t.relname::text;
                    END LOOP;
                END LOOP;
            END $$;
            """);
        // A sleep under way, a dose that's within its interval, and a reaction: what would change another's answers most.
        await AskAsync(app.Database, """UPDATE "SleepSessions" SET "EndTime" = NULL, "StartTime" = now() - interval '20 minutes' WHERE "Id" = 5000""");
        if (feed is { } id) await AskAsync(app.Database, $"UPDATE \"FeedingEntries\" SET \"ClientId\" = '{id}' WHERE \"Id\" = {Theirs}");
        Assert.All(await RowsAsync(app.Database, $"WHERE household_id = '{Other}'"), t => Assert.True(t.Value.Count == 1, t.Key));
    }

    /// <summary>Feeding's own filters come off by name, one or both, and the home's stays. So it does on the two tables between that no class stands for, and on what's included.</summary>
    [Fact]
    public async Task Taking_off_feedings_own_filters_leaves_the_homes_on()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await TheirsAsync(app);
        await AskAsync(app.Database, $"UPDATE \"FeedingEntries\" SET \"IsDeleted\" = true WHERE \"Id\" = {Theirs}");
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        string[][] off = [[], [FeedingContext.Deleted], [FeedingContext.Whose], [FeedingContext.Deleted, FeedingContext.Whose]];
        var types = db.Model.GetEntityTypes().Where(t => t.BaseType is null && t.IsKeptApart()).ToList();
        Assert.Equal(28, types.Count);
        Assert.Equal(["FoodReactionFoods", "SolidFoodClassifications"], types.Where(t => t.HasSharedClrType).Select(t => t.GetTableName()!).Order(StringComparer.Ordinal));
        using (WhoseRecords.Everyone())
        foreach (var type in types)
        {
            var count = (Func<string[], Task<int>>)typeof(ApartTests).GetMethod(nameof(Counter), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.MakeGenericMethod(type.ClrType).Invoke(null, [db, type.Name, type.HasSharedClrType])!;
            foreach (var filters in off)
            {
                Assert.True(await count(filters) == 0, $"{type.Name} without {string.Join(" and ", filters)}");
                using (CurrentHome.None()) Assert.True(await count(filters) == 0, $"{type.Name}, asked for nobody's home");
            }

            // And it's there to be found, by its own.
            using (CurrentHome.Be(Other)) Assert.True(await count([FeedingContext.Deleted, FeedingContext.Whose]) == 1, type.Name);
        }

        // In the other home's own work, this one's child is as gone.
        using (CurrentHome.Be(Other))
        {
            Assert.Equal([Theirs], await db.Babies.Select(b => b.Id).ToListAsync(Ct));
            using var wrong = WhoseRecords.Of(1);
            db.FeedingEntries.Add(new() { DateTime = DateTime.UtcNow, IsBF = true });
            await Assert.ThrowsAsync<ChildGoneException>(() => db.SaveChangesAsync(Ct));
        }
    }

    private static Func<string[], Task<int>> Counter<T>(FeedingContext db, string name, bool shared) where T : class => filters =>
    {
        var rows = shared ? db.Set<T>(name) : db.Set<T>();
        // With an empty list EF Core would be asked to take off none, and that's the same as not asking.
        return (filters.Length == 0 ? rows : rows.IgnoreQueryFilters(filters)).CountAsync(r => EF.Property<Guid>(r, HomesApart.Property) == Other, Ct);
    };

    /// <summary>The first home's child came with a migration, which runs once. A later home's comes as it begins, and only the once, whatever has become of them.</summary>
    [Fact]
    public async Task A_later_home_begins_with_a_child_to_name()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        const string Child = """SELECT (to_jsonb(b) - 'household_id' - 'Id' - 'ClientId' - 'CreatedAt')::text FROM "Babies" b WHERE household_id = '""";
        using (CurrentHome.Be(Other))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var begins = Assert.Single(scope.ServiceProvider.GetServices<IBeginsAHome>(), b => b.Part == "feeding");
            await begins.BeginAsync(Ct);
            await begins.BeginAsync(Ct);
            Assert.Equal(await AskAsync(app.Database, $"{Child}{Containers.Home}'"), await AskAsync(app.Database, $"{Child}{Other}'"));
            await AskAsync(app.Database, $"UPDATE \"Babies\" SET \"IsDeleted\" = true WHERE household_id = '{Other}'");
            await begins.BeginAsync(Ct);
        }

        Assert.Equal(["1"], await AskAsync(app.Database, $"SELECT count(*) FROM \"Babies\" WHERE household_id = '{Other}'"));
    }

    /// <summary>The database refuses it as well, whatever asks: a record of one home can't be of another's child, medicine or food.</summary>
    [Fact]
    public async Task A_record_cant_be_tied_to_another_homes()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await TheirsAsync(app);
        using var api = await app.ApiAsync();
        var food = await api.FoodAsync("Oats");
        foreach (var sql in (string[])
        [
            $"""INSERT INTO "MedicationDoses" ("BabyId", "MedicineId", "AdministeredAt", "CreatedAt", "IsDeleted") VALUES (1, {Theirs}, now(), now(), false)""",
            $"""INSERT INTO "SleepSessions" ("BabyId", "StartTime", "CreatedAt", "IsDeleted") VALUES ({Theirs}, now(), now(), false)""",
            $"""INSERT INTO "SolidFoodHierarchy" ("ParentId", "ChildId") VALUES ({food.Id}, {Theirs})""",
        ]) Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, (await Assert.ThrowsAsync<PostgresException>(() => AskAsync(app.Database, sql))).SqlState);
    }

    [Fact]
    public async Task What_is_kept_is_the_homes_own()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(1) });
        var before = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        await TheirsAsync(app);
        var after = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        after.DeletedBefore = before.DeletedBefore; // So long before it was asked.
        Assert.Equal(before, after);
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, Time = Rest.Ago(2) });
        Assert.True((await api.GetAsync<GetRecordsKeptResponse>("files/kept")).SizeBytes > before.SizeBytes);
    }

    /// <summary>A page that's open is told of its own home's changes, and never that something happened in another.</summary>
    [Fact]
    public async Task An_open_page_hears_of_its_own_home_alone()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        await using var page = new HubConnectionBuilder().WithUrl(new Uri(app.Address, "feeding/hubs/live"), o => o.Headers["Authorization"] = api.DefaultRequestHeaders.Authorization!.ToString()).Build();
        var told = new ConcurrentQueue<string>();
        page.On<string>("changed", told.Enqueue);
        await page.StartAsync(Ct);
        await UntilAsync(() => told.Count == 1);
        var (live, signal) = (app.Services.GetRequiredService<Live>(), app.Services.GetRequiredService<IRealTimeService>());
        string theirs;
        using (CurrentHome.Be(Other))
        {
            var before = await live.VersionAsync(Ct);
            await signal.NotifyDataChanged();
            theirs = await live.VersionAsync(Ct);
            Assert.NotEqual(before, theirs);
        }

        // One after the other on the same connection, so theirs would have come first.
        await signal.NotifyDataChanged();
        await UntilAsync(() => told.Count > 1);
        Assert.Equal(await live.VersionAsync(Ct), told.Last());
        Assert.Equal(2, told.Count);
        using (CurrentHome.Be(Other)) Assert.Equal(theirs, await live.VersionAsync(Ct));
    }

    private static async Task UntilAsync(Func<bool> so)
    {
        for (var tries = 0; !so(); tries++)
        {
            Assert.True(tries < 400, "It didn't come.");
            await Task.Delay(25, Ct);
        }
    }

    /// <summary>What waits between two pages is the home's: the same person in another home has none of it, and holding one there takes nothing's place here.</summary>
    [Fact]
    public async Task What_waits_between_pages_waits_in_its_home()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var held = app.Services.GetRequiredService<HeldFiles>();
        var sam = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("sub", "sam"), new("iss", "https://here")], "test"));
        var ours = await held.HoldAsync(sam, HeldFiles.File, [1], TimeSpan.FromMinutes(1));
        using (CurrentHome.Be(Other))
        {
            Assert.Null(await held.FindAsync(sam, HeldFiles.File, ours, Ct));
            var theirs = await held.HoldAsync(sam, HeldFiles.File, [2], TimeSpan.FromMinutes(1));
            await held.DropAsync(sam, HeldFiles.File, ours);
            Assert.Equal([2], await held.FindAsync(sam, HeldFiles.File, theirs, Ct));
        }

        Assert.Equal([1], await held.FindAsync(sam, HeldFiles.File, ours, Ct));
    }

    private static IEnumerable<MethodDescriptor> Methods() => typeof(TodayReflection).Assembly.GetTypes().Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal))
        .Select(t => (FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!).SelectMany(f => f.Services).SelectMany(s => s.Methods);

    private static bool IsId(FieldDescriptor field) => field.FieldType == FieldType.Int32 && (field.Name == "id" || Regex.IsMatch(field.Name, "_ids?$") || field.Name is "made_from" or "even_if_reacted");

    /// <summary>A request with each id in it the one given, and something in whatever else it has.</summary>
    private static IMessage Filled(MessageDescriptor of, int baby, int id, int depth = 0)
    {
        var message = of.Parser.ParseFrom(Array.Empty<byte>());
        foreach (var field in of.Fields.InDeclarationOrder())
        {
            object? value = field.Name switch
            {
                WhoseInterceptor.Field => baby,
                "time_zone" => "UTC",
                "client_id" => Guid.NewGuid().ToString(),
                "confirm" => "DELETE",
                _ when field.FieldType == FieldType.Message && field.MessageType.FullName == "google.protobuf.Timestamp" => Rest.Ago(field.Name.StartsWith("end", StringComparison.Ordinal) || field.Name is "to" or "until" or "before" ? 1 : 2),
                _ when field.FieldType == FieldType.Message && (field.IsMap || field.MessageType.File.Package != "feeding.v1" || depth > 2) => null,
                _ when field.FieldType == FieldType.Message => Filled(field.MessageType, baby, id, depth + 1),
                _ when IsId(field) => id,
                _ when field.FieldType == FieldType.Int32 => 1,
                _ when field.FieldType == FieldType.Double => 1.0,
                _ when field.FieldType == FieldType.Bool => !field.Name.Contains("delete", StringComparison.Ordinal),
                _ when field.FieldType == FieldType.String => Regex.IsMatch(field.Name, "date|day|^(from|to|start|end|until|before)$") ? DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : field.Name is "name" or "title" ? $"Some {id}" : null,
                _ when field.FieldType == FieldType.Enum => field.EnumType.Values[^1].Number,
                _ => null,
            };
            if (value is null) continue;
            if (field.IsRepeated) ((System.Collections.IList)field.Accessor.GetValue(message)).Add(value);
            else field.Accessor.SetValue(message, value);
        }

        return message;
    }

    /// <summary>As an app sends it: the ids where the address has a place for them, one field as the body, or all of it.</summary>
    private static HttpRequestMessage Ask(MethodDescriptor method, IMessage request, int baby, int id)
    {
        var rule = method.GetOptions().GetExtension(Google.Api.AnnotationsExtensions.Http);
        var (verb, path) = rule.PatternCase switch
        {
            Google.Api.HttpRule.PatternOneofCase.Get => (HttpMethod.Get, rule.Get), Google.Api.HttpRule.PatternOneofCase.Post => (HttpMethod.Post, rule.Post),
            Google.Api.HttpRule.PatternOneofCase.Put => (HttpMethod.Put, rule.Put), _ => (HttpMethod.Delete, rule.Delete),
        };
        var json = JsonNode.Parse(JsonFormatter.Default.Format(request))!.AsObject();
        path = Regex.Replace(path, @"\{([^}=]*)[^}]*\}", m => m.Groups[1].Value.EndsWith("id", StringComparison.Ordinal) ? $"{id}" : json[m.Groups[1].Value]?.ToString() ?? "1");
        var address = $"feeding{path}{(rule.Body == "*" || method.InputType.FindFieldByName(WhoseInterceptor.Field) is null ? "" : $"?baby_id={baby}")}";
        if (rule.Body != "*")
            // What isn't in the body or the path goes in the address.
            foreach (var (name, value) in json.Where(f => f.Value is JsonValue && f.Key is not ("babyId" or "id") && !string.Equals(f.Key, rule.Body, StringComparison.OrdinalIgnoreCase)))
                address += $"{(address.Contains('?') ? '&' : '?')}{name}={Uri.EscapeDataString(value!.ToString())}";
        var ask = new HttpRequestMessage(verb, address);
        var body = rule.Body == "*" ? json : rule.Body.Length > 0 ? json[method.InputType.FindFieldByName(rule.Body).JsonName] ?? new JsonObject() : null;
        if (body is not null) ask.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return ask;
    }

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f-]{27}|\d+(?:[.:,]\d+)*")]
    private static partial Regex Figures();

    /// <summary>The answer without its figures: two that differ only in which id was asked for are the same.</summary>
    private static string Plain(string text) => Figures().Replace(text, "#");

    /// <summary>What an answer says. A workbook is packed, so what's in it is taken out: packed, a word of theirs would go unseen.</summary>
    private static async Task<string> ReadAsync(HttpResponseMessage answer)
    {
        var bytes = await answer.Content.ReadAsByteArrayAsync(Ct);
        if (bytes is not [(byte)'P', (byte)'K', ..]) return Encoding.UTF8.GetString(bytes);
        using var packed = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
        var said = new StringBuilder();
        foreach (var entry in packed.Entries.Where(e => e.FullName.Contains("sheet", StringComparison.Ordinal)))
        {
            using var text = new StreamReader(await entry.OpenAsync(Ct));
            said.Append(entry.FullName).Append('\n').Append(await text.ReadToEndAsync(Ct)).Append('\n');
        }

        return said.ToString();
    }

    /// <summary>Every method there is, asked with the other home's child, and with each id in it one of theirs. What's said is what's said of an id that nothing has, and their rows are as they were.</summary>
    [Fact]
    public async Task To_every_method_another_homes_is_as_if_it_werent_there()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        await TheirsAsync(app);
        using var api = await app.ApiAsync();
        await app.GiveAsync("feeding.clear");
        var theirs = await RowsAsync(app.Database, $"WHERE household_id = '{Other}'");
        List<string> wrong = [];
        var (withIds, asked) = (0, 0);
        // What only looks goes first, and what deletes last.
        foreach (var method in Methods().OrderBy(m => m.GetOptions().GetExtension(Google.Api.AnnotationsExtensions.Http).PatternCase is Google.Api.HttpRule.PatternOneofCase.Get ? 0 : m.Name.StartsWith("Delete", StringComparison.Ordinal) || m.Name.StartsWith("Clear", StringComparison.Ordinal) ? 2 : 1))
        {
            async Task<(HttpStatusCode Code, string Text)> SaidAsync(int baby, int id)
            {
                using var ask = Ask(method, Filled(method.InputType, baby, id), baby, id);
                using var answer = await api.SendAsync(ask, Ct);
                return (answer.StatusCode, await ReadAsync(answer));
            }

            asked++;
            if (method.InputType.FindFieldByName(WhoseInterceptor.Field) is not null)
            {
                var (code, text) = await SaidAsync(Theirs, Nobodys);
                if (code != HttpStatusCode.NotFound || !text.Contains("Child not found", StringComparison.Ordinal)) wrong.Add($"{method.Name}, their child: {(int)code} {text}");
            }

            var (one, other) = (await SaidAsync(1, Theirs), await SaidAsync(1, Nobodys));
            if (one.Code != other.Code || Plain(one.Text) != Plain(other.Text)) wrong.Add($"{method.Name}, their id: {(int)one.Code} {one.Text}\n  and nobody's: {(int)other.Code} {other.Text}");
            if (one.Text.Contains("theirsonly", StringComparison.Ordinal)) wrong.Add($"{method.Name} shows theirs: {one.Text}");
            if ((int)one.Code >= 500) wrong.Add($"{method.Name}: {(int)one.Code} {one.Text}");
            if (one.Text.Contains($"{Theirs}", StringComparison.Ordinal) || one.Code == HttpStatusCode.NotFound) withIds++;
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.True(asked > 90 && withIds > 20, $"{asked} methods, {withIds} that looked for the id.");
        Assert.Equal(theirs, await RowsAsync(app.Database, $"WHERE household_id = '{Other}'"));
        Assert.Equal(["0"], await AskAsync(app.Database, $"""SELECT (SELECT count(*) FROM "FeedingEntries" WHERE household_id = '{Containers.Home}' AND "OtherMilkFoodId" = {Theirs}) + (SELECT count(*) FROM "Babies" WHERE household_id = '{Containers.Home}' AND "UsualMilkFoodId" = {Theirs})"""));
    }

    [GeneratedRegex(@"\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\}")]
    private static partial Regex Place();

    /// <summary>Every page, piece and form, for their child and with their ids. None shows or says a thing of theirs, or differs from one that isn't there.</summary>
    [Fact]
    public async Task On_every_address_another_homes_is_as_if_it_werent_there()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using (var api = await app.ApiAsync()) await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        await TheirsAsync(app);
        var adult = await app.SignInAsync("sam");
        await app.GiveAsync("feeding.clear", "sam");
        var theirs = await RowsAsync(app.Database, $"WHERE household_id = '{Other}'");
        string[] kinds = ["feed", "nappy", "sleep", "dose", "measurement", "event", "solids", "reaction"];
        var addresses = app.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("feeding/", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(e.RoutePattern.RawText, "_assets|/v1/|feeding\\.v1|hubs|camera/whep"))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Where(m => m is "GET" or "POST" or "DELETE").Select(m => (Method: m, Path: "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .SelectMany(a => a.Path.Contains("{Kind}", StringComparison.OrdinalIgnoreCase) ? kinds.Select(k => (a.Method, a.Path.Replace("{Kind}", k, StringComparison.OrdinalIgnoreCase))) : [a]).Distinct().ToList();
        Assert.True(addresses.Count > 80, $"Only {addresses.Count} found.");
        List<string> wrong = [];
        foreach (var (method, path) in addresses.OrderBy(a => a.Method == "GET" ? 0 : 1))
        {
            async Task<(HttpStatusCode Code, string Text)> SaidAsync(int baby, int id)
            {
                var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var at = Place().Replace(path, p => p.Value.ToUpperInvariant() is var place && place.Contains("DATE", StringComparison.Ordinal) ? today : place.Contains("MEAL}", StringComparison.Ordinal) ? "lunch" : place.Contains("NAME", StringComparison.Ordinal) ? "sleep" : path.Contains("sitting", StringComparison.Ordinal) ? $"food-{id}" : $"{id}");
                using var ask = new HttpRequestMessage(new HttpMethod(method), $"{at}?baby={baby}&id={id}&food={id}&foodId={id}&medicine={id}&of={id}");
                if (method != "GET")
                {
                    var token = Regex.Match(await adult.GetStringAsync("/feeding/log/feed?baby=1", Ct), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
                    ask.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["baby"] = $"{baby}", ["id"] = $"{id}", ["food"] = $"{id}", ["medicine"] = $"{id}", ["meal"] = $"{id}", ["confirm"] = "no" });
                }

                using var answer = await adult.SendAsync(ask, Ct);
                return (answer.StatusCode, await ReadAsync(answer) + " " + answer.Headers.Location);
            }

            foreach (var (what, baby, id, nobodys) in ((string, int, int, int)[])[("their child", Theirs, 1, Nobodys), ("their id", 1, Theirs, 1)])
            {
                var (one, other) = (await SaidAsync(baby, id), await SaidAsync(nobodys, what == "their id" ? Nobodys : id));
                if (one.Code != other.Code) wrong.Add($"{method} {path}, {what}: {(int)one.Code}, and nobody's {(int)other.Code}");
                if (one.Text.Contains("theirsonly", StringComparison.Ordinal)) wrong.Add($"{method} {path}, {what}: shows theirs");
                if ((int)one.Code >= 500) wrong.Add($"{method} {path}, {what}: {(int)one.Code}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.Equal(theirs, await RowsAsync(app.Database, $"WHERE household_id = '{Other}'"));
    }

    /// <summary>Every tool: with their child's number as whose it is, and with their ids.</summary>
    [Fact]
    public async Task To_every_tool_another_homes_is_as_if_it_werent_there()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using (var api = await app.ApiAsync()) await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        await TheirsAsync(app);
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(app.Address, "mcp"), TransportMode = HttpTransportMode.StreamableHttp }, await app.AssistantAsync(), ownsHttpClient: true), cancellationToken: Ct);
        var theirs = await RowsAsync(app.Database, $"WHERE household_id = '{Other}'");
        var ours = new FeedingModule().Tools.SelectMany(t => t.GetMethods()).Select(m => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>(m)?.Name).OfType<string>().ToHashSet();
        List<string> wrong = [];
        var asked = 0;
        foreach (var tool in (await client.ListToolsAsync(cancellationToken: Ct)).Where(t => ours.Contains(t.Name) && !t.Name.Contains("lumen", StringComparison.Ordinal)))
        {
            var schema = tool.ProtocolTool.InputSchema;
            var properties = schema.TryGetProperty("properties", out var has) ? has.EnumerateObject().ToList() : [];
            var required = schema.TryGetProperty("required", out var must) ? must.EnumerateArray().Select(r => r.GetString()!).ToHashSet() : [];
            async Task<string> SaidAsync(int? child, int id)
            {
                Dictionary<string, object?> values = [];
                foreach (var p in properties)
                {
                    var type = p.Value.TryGetProperty("type", out var of) ? of.ToString() : "";
                    if (p.Name == "child") { if (child is { } whose) values[p.Name] = $"{whose}"; }
                    else if (p.Name == "id" || p.Name.EndsWith("Id", StringComparison.Ordinal)) values[p.Name] = type.Contains("integer", StringComparison.Ordinal) ? id : $"food-{id}";
                    else if (p.Name.EndsWith("Ids", StringComparison.Ordinal)) values[p.Name] = new[] { id };
                    else if (required.Contains(p.Name)) values[p.Name] = p.Value.TryGetProperty("enum", out var choices) ? choices[0].GetString() : type.Contains("array", StringComparison.Ordinal) ? Array.Empty<int>() : type.Contains("integer", StringComparison.Ordinal) || type.Contains("number", StringComparison.Ordinal) ? 1 : p.Name is "start" or "end" ? "2026-12-01 10:00" : p.Name is "from" or "to" or "date" ? "2026-12-01" : $"Some {id}";
                }

                var said = await client.CallToolAsync(tool.Name, values, cancellationToken: Ct);
                return $"{said.IsError == true} {string.Join('\n', said.Content.OfType<TextContentBlock>().Select(c => c.Text))}";
            }

            asked++;
            List<(string, int?, int, int?, int)> ways = [("their id", null, Theirs, null, Nobodys)];
            if (properties.Any(p => p.Name == "child")) ways.Add(("their child", Theirs, 1, Nobodys, 1));
            foreach (var (what, child, id, nobody, none) in ways)
            {
                var (one, other) = (await SaidAsync(child, id), await SaidAsync(nobody, none));
                // What's held for a yes has a random name of its own.
                if (Words(one) != Words(other)) wrong.Add($"{tool.Name}, {what}: {one}\n  and nobody's: {other}");
                if (one.Contains("theirsonly", StringComparison.Ordinal)) wrong.Add($"{tool.Name}, {what}, shows theirs: {one}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.True(asked > 50, $"Only {asked} tools.");
        Assert.Equal(theirs, await RowsAsync(app.Database, $"WHERE household_id = '{Other}'"));

        static string Words(string text) => Plain(Regex.Replace(text, "callId \"[^\"]+\"", "callId"));
    }
}
