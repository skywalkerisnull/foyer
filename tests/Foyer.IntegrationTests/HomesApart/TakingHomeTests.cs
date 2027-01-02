using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Data;
using Foyer.Host.TakingHome;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>A home's own copy (ADR-0028, section 11) has everything of the home's and nothing else's, whatever tables there come to be.</summary>
public sealed partial class TakingHomeTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Some = ["mise", "tablinum"], All = ["mise", "prospera", "potager", "tablinum", "feeding"];

    private Task<Arrangement> StartAsync(bool split, params string[] parts) => Arrangement.StartAsync(services, split, parts, () => parts.Select(p => (IModule)(p switch
    {
        "mise" => new Mise.Server.MiseModule(), "prospera" => new Prospera.Server.ProsperaModule(), "potager" => new Potager.PotagerModule(), "tablinum" => new Tablinum.TablinumModule(), _ => new Feeding.Module.FeedingModule(),
    })).ToArray(), null, "--Push:Enabled=false", "--Files:Store=database");

    private static async Task PressAsync(HttpClient browser, string what)
    {
        var page = await browser.GetStringAsync("/settings/export", Ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value });
        using var said = await browser.PostAsync("/settings/export/" + what, form, Ct);
        Assert.Equal("/settings/export", said.Headers.Location?.OriginalString);
    }

    private static async Task<ZipArchive> GetAsync(HttpClient browser)
    {
        await PressAsync(browser, "start");
        for (var i = 0; i < 300; i++)
        {
            using var file = await browser.GetAsync("/settings/export/file", Ct);
            if (file.StatusCode == HttpStatusCode.OK)
            {
                Assert.Equal("application/zip", file.Content.Headers.ContentType?.MediaType);
                return new(new MemoryStream(await file.Content.ReadAsByteArrayAsync(Ct)));
            }

            var page = await browser.GetStringAsync("/settings/export", Ct);
            Assert.False(page.Contains("couldn’t be made", StringComparison.Ordinal) || page.Contains("couldn&#x2019;t be made", StringComparison.Ordinal), Plain(page));
            await Task.Delay(100, Ct);
        }

        throw new TimeoutException("The copy wasn't made.");
    }

    private static string Plain(string page) => Regex.Replace(page, "<[^>]*>", " ");

    private static string Text(ZipArchive zip, string name)
    {
        using var read = new StreamReader(Assert.Single(zip.Entries, e => e.FullName == name).Open());
        return read.ReadToEnd();
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task It_has_every_column_of_every_table_of_the_homes_but_for_what_it_says_it_leaves_out(bool split)
    {
        var parts = split ? Some : All;
        await using var foyer = await StartAsync(split, parts);
        using var sam = await foyer.SignInAsync("sam");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var there = await Catalogue.ReadAsync(data, $"({string.Join(',', parts.Append("home").Select(p => $"'{p}'"))})");
        var homes = there.Tables.Where(t => !Whose.Installations.ContainsKey(t)).ToList();
        var words = await Planted.InAsync(data, foyer.Home, homes.Append("home.sign_ins").Where(t => t != "home.exports"), new Dictionary<string, string>
        {
            // The level that's the home's own. Another is planted below.
            ["home.setting_values.level"] = "4", ["home.setting_changes.level"] = "4", ["home.settings_version.id"] = "9", ["prospera.account_numbers.key_id"] = "99",
        }, Ct);
        await DoAsync(data, "INSERT INTO home.setting_values (setting, level, person_id, subject, value, locked, version) VALUES ('zqother', 6, (SELECT min(id::text)::uuid FROM home.people), '', 'zqother', false, 1), ('zqother', 3, NULL, '', 'zqother', false, 1)");
        var photo = (Guid)(await AskAsync(data, "SELECT id FROM mise.recipe_photos"))!;
        using (foyer.InItsHome()) await foyer.Of("mise").Services.GetRequiredKeyedService<IFiles>("mise").PutAsync($"recipe-photos/{photo}/large.jpg", new MemoryStream("zqphoto"u8.ToArray()), "image/jpeg", Ct);

        // Money is closed to everyone until they're let in, adults too.
        await DoAsync(data, "INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'prospera', true, now() FROM home.people WHERE name ILIKE 'sam%'");
        await Arrangement.SettleAsync();

        using var zip = await GetAsync(sam);
        var page = JsonSerializer.Deserialize<ExportPage>(Text(zip, ExportPage.Page), TakenPart.Plain)!;
        Assert.Equal(foyer.Home, page.Home);
        Assert.Equal(parts.Append("home").Order(), page.Parts.Select(p => p.Part).Order());
        var taken = page.Parts.SelectMany(p => p.Tables.Select(t => $"{p.Part}.{t.Name}")).ToHashSet();
        var back = page.Parts.SelectMany(p => p.KeptBack.Where(k => !k.IsElsewhere).Select(k => (Table: $"{p.Part}.{k.Table}", k.Columns, k.Why))).ToList();
        var whole = back.Where(k => k.Columns.Count == 0).Select(k => k.Table).ToHashSet();

        // The database and the copy know the same tables: none is missing without a word, and none is the installation's.
        Assert.Empty(homes.Except(taken).Except(whole));
        Assert.Empty(taken.Except(homes));
        // What's said to be left out is there to be left out.
        Assert.Empty(whole.Except(there.Tables));
        foreach (var (table, columns, _) in back)
            foreach (var column in columns) Assert.True(await AskAsync(data, $"SELECT 1 FROM information_schema.columns WHERE table_schema || '.' || table_name = '{table}' AND column_name = '{column}'") is not null, $"{table}.{column}");

        // Every row is there, and each column's word, but for those left out.
        var all = zip.Entries.Where(e => e.FullName.Contains('/', StringComparison.Ordinal)).ToDictionary(e => e.FullName, e => Text(zip, e.FullName));
        foreach (var table in taken.Except(whole))
        {
            var (part, name) = (table.Split('.')[0], table.Split('.')[1]);
            using var rows = JsonDocument.Parse(all[$"{part}/tables/{name}.json"]);
            Assert.Equal(page.Parts.Single(p => p.Part == part).Tables.Single(t => t.Name == name).Rows, rows.RootElement.GetArrayLength());
            // A number or a day has no word to look for, so each column is looked for by its name.
            if (rows.RootElement.GetArrayLength() > 0)
            {
                var has = rows.RootElement[0].EnumerateObject().Select(c => c.Name).Order(StringComparer.Ordinal);
                var should = ((string)(await AskAsync(data, $"SELECT string_agg(attname, ',') FROM pg_attribute WHERE attrelid = to_regclass('{Planted.Quoted(table)}') AND attnum > 0 AND NOT attisdropped"))!).Split(',')
                    .Except(["household_id", .. back.Where(k => k.Table == table).SelectMany(k => k.Columns)]).Order(StringComparer.Ordinal);
                Assert.True(should.SequenceEqual(has), $"{table}: {string.Join(',', should)} in place of {string.Join(',', has)}");
            }

            if (table is not ("home.setting_values" or "home.setting_changes")) Assert.True(Convert.ToInt64(await AskAsync(data, $"SELECT count(*) FROM {Planted.Quoted(table)}"), null) == rows.RootElement.GetArrayLength(), table);
        }

        var text = string.Concat(all.Values);
        Assert.Empty(words.Where(w => IsBack(w) == text.Contains(w.Says, StringComparison.Ordinal)).Select(w => $"{w.Table}.{w.Column} {(IsBack(w) ? "is in it" : "isn't in it")}"));
        Assert.DoesNotContain("zqother", text, StringComparison.Ordinal);

        // What's kept as bytes is a file, and its row says which.
        var paper = words.Single(w => w is { Table: "tablinum.paper_files", Column: "content" });
        var called = JsonDocument.Parse(all["tablinum/tables/paper_files.json"]).RootElement[0].GetProperty("content").GetString()!;
        Assert.StartsWith("documents/paper_files/", called, StringComparison.Ordinal);
        Assert.Equal(paper.Says + " and something after it", all["tablinum/" + called]);
        Assert.Equal("zqphoto", all[$"mise/files/recipe-photos/{photo}/large.jpg"]);
        Assert.Equal($"recipe-photos/{photo}/small.jpg", Assert.Single(page.Parts.Single(p => p.Part == "mise").Missing));

        // And it's said in words.
        var words2 = Text(zip, "README.txt");
        Assert.Contains("cook_help_messages", words2, StringComparison.Ordinal);
        Assert.Contains(KeptBack.Own, words2, StringComparison.Ordinal);
        // Everything that was left out is, by its name.
        Assert.DoesNotContain(page.Parts.SelectMany(p => p.KeptBack), k => !words2.Contains(k.Table, StringComparison.Ordinal) || !words2.Contains(k.Why, StringComparison.Ordinal) || k.Columns.Any(c => !words2.Contains(c, StringComparison.Ordinal)));
        Assert.Equal(!split, words2.Contains("What “Start again” kept", StringComparison.Ordinal));

        bool IsBack(Planted.Word w) => whole.Contains(w.Table) && !taken.Contains(w.Table) || back.Any(k => k.Table == w.Table && k.Columns.Contains(w.Column));
    }

    /// <summary>A column that looks like a key or a sign-in is left out, or has a reason here.</summary>
    [Fact]
    public async Task Nothing_that_looks_like_a_secret_goes_in_unless_its_said_why()
    {
        Dictionary<string, string> fine = new()
        {
            ["feature_choices.subject"] = "what a feature is for, such as a child", ["setting_values.subject"] = "the same", ["setting_changes.subject"] = "the same",
            ["scenario_changes.subject_id"] = "what a what-if is about", ["scenario_changes.subject_name"] = "the same",
            ["ChatMessages.CompletionTokens"] = "how long an answer was", ["ChatMessages.PromptTokens"] = "the same",
            ["paper_files.content"] = "a home's own papers",
        };
        await using var foyer = await StartAsync(split: false, All);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        List<string> wrong = [], looked = [];
        foreach (var part in foyer.Front.Services.GetServices<PartTables>())
        {
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            var back = part.Schema == "home" ? HomesKeptBack.All : foyer.Front.Services.GetRequiredService<Host.Parts.ModuleSet>().Here.Single(m => m.Info.Id == part.Schema).KeptBack;
            foreach (var column in HomesTables.Of(part.Open(scope.ServiceProvider), part.Schema).SelectMany(t => t.Table.Columns))
            {
                if (!(Secret().IsMatch(column.Name) || column.StoreType == "bytea") || back.Any(k => k.Table == column.Table.Name && k.Where is null && (k.Columns.Length == 0 || k.Columns.Contains(column.Name)))) continue;
                var name = $"{column.Table.Name}.{column.Name}";
                (fine.ContainsKey(name) ? looked : wrong).Add(name);
            }
        }

        Assert.Empty(wrong);
        Assert.Empty(fine.Keys.Except(looked));
    }

    private sealed class Note
    {
        public Guid Id { get; set; }
        public string Says { get; set; } = "";
        public byte[] Scan { get; set; } = [];
    }

    private sealed class NotesDbContext(DbContextOptions<NotesDbContext> options) : PartDbContext(options)
    {
        protected override void OnPartModelCreating(ModelBuilder model) => model.Entity<Note>().ToTable("notes", "notes");
    }

    [Fact]
    public async Task One_homes_copy_has_nothing_of_anothers()
    {
        await using var made = new ServiceCollection().AddLogging().AddSingleton(NpgsqlDataSource.Create(await services.NewDatabaseAsync())).AddModuleDatabase<NotesDbContext>("notes").BuildServiceProvider();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        await InAsync(a, async db =>
        {
            await db.Database.EnsureCreatedAsync(Ct);
            db.Add(new Note { Id = Guid.NewGuid(), Says = "Ours", Scan = "%PDF-ours"u8.ToArray() });
            await db.SaveChangesAsync(Ct);
        });
        await InAsync(b, async db =>
        {
            db.Add(new Note { Id = Guid.NewGuid(), Says = "Theirs", Scan = "%PDF-theirs"u8.ToArray() });
            await db.SaveChangesAsync(Ct);
        });
        using var copy = new MemoryStream();
        await InAsync(a, db => HomesTables.WriteAsync("notes", "notes", db, [], [], copy, Ct));
        using var zip = new ZipArchive(copy);
        var row = Assert.Single(JsonDocument.Parse(Text(zip, "tables/notes.json")).RootElement.EnumerateArray());
        Assert.Equal("Ours", row.GetProperty("Says").GetString());
        Assert.EndsWith(".pdf", row.GetProperty("Scan").GetString(), StringComparison.Ordinal);
        Assert.Equal("%PDF-ours", Text(zip, row.GetProperty("Scan").GetString()!));
        Assert.Equal(3, zip.Entries.Count);

        async Task InAsync(Guid home, Func<NotesDbContext, Task> work)
        {
            using var _ = CurrentHome.Be(home);
            await using var scope = made.CreateAsyncScope();
            await work(scope.ServiceProvider.GetRequiredService<NotesDbContext>());
        }
    }

    /// <summary>Until step 6 is done in every part, a second home would be in the first one's copy.</summary>
    [Fact]
    public async Task With_two_homes_a_part_without_the_home_in_its_tables_gives_nothing()
    {
        await using var foyer = await StartAsync(split: false, Some);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await DoAsync(data, "INSERT INTO home.households (id, name, created_at) VALUES (gen_random_uuid(), 'Another', now())");
        using var home = foyer.InItsHome();
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var tables = scope.ServiceProvider.GetServices<PartTables>().Single(t => t.Schema == "tablinum");
        using var copy = new MemoryStream();
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HomesTables.WriteAsync("tablinum", "tablinum", tables.Open(scope.ServiceProvider), [], [], copy, Ct));
        Assert.Contains("more than one home", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Setting("home.export_kept")]
    public async Task Its_for_whoever_asked_has_what_they_may_open_and_goes_when_its_days_are_up()
    {
        await using var foyer = await StartAsync(split: false, Some);
        using var sam = await foyer.SignInAsync("sam");
        using var alex = await foyer.SignInAsync("alex");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await DoAsync(data, "INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'tablinum', false, now() FROM home.people WHERE name ILIKE 'sam%'");
        await Arrangement.SettleAsync();

        using (var zip = await GetAsync(sam))
        {
            Assert.Equal(["home", "mise"], JsonSerializer.Deserialize<ExportPage>(Text(zip, ExportPage.Page), TakenPart.Plain)!.Parts.Select(p => p.Part));
            Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("tablinum/", StringComparison.Ordinal));
            Assert.Contains("Closed to whoever asked for this copy, so not in it: Tablinum. The records are still in Foyer", Text(zip, "README.txt"), StringComparison.Ordinal);
            Assert.DoesNotContain("Not running", Text(zip, "README.txt"), StringComparison.Ordinal);
        }

        // Another adult's isn't this one, and a child and an assistant have none.
        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync("/settings/export/file", Ct)).StatusCode);
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("/denied", (await robin.GetAsync("/settings/export/file", Ct)).Headers.Location?.OriginalString, StringComparison.Ordinal);
        using var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync("/v1/home/export", Ct)).StatusCode);
        using var helper = await foyer.AssistantAsync("parent");
        Assert.NotEqual(HttpStatusCode.OK, (await helper.PostAsync("/v1/home/export", new StringContent("{}", Encoding.UTF8, "application/json"), Ct)).StatusCode);

        // Let out of another part since, they can't get it any more.
        await DoAsync(data, "INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, 'mise', false, now() FROM home.people WHERE name ILIKE 'sam%'");
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await sam.GetAsync("/settings/export/file", Ct)).StatusCode);
        await DoAsync(data, "DELETE FROM home.person_access WHERE what = 'mise'");
        await Arrangement.SettleAsync();

        // Three days, unless they've said otherwise.
        var exports = foyer.Front.Services.GetRequiredService<HomeExports>();
        using var home = foyer.InItsHome();
        await DoAsync(data, "UPDATE home.exports SET done_at = now() - interval '2 days 23 hours'");
        await exports.RoundAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/settings/export/file", Ct)).StatusCode);
        await DoAsync(data, "UPDATE home.exports SET done_at = now() - interval '3 days 1 hour'");
        await exports.RoundAsync(Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await sam.GetAsync("/settings/export/file", Ct)).StatusCode);
        Assert.Equal(0L, await AskAsync(data, "SELECT (SELECT count(*) FROM home.exports) + (SELECT count(*) FROM home.files WHERE name LIKE '%exports/%')"));
    }

    /// <summary>A container that stopped in the middle leaves it to the next.</summary>
    [Fact]
    public async Task One_that_was_left_half_made_is_made_by_the_next()
    {
        await using var foyer = await StartAsync(split: false, Some);
        using var sam = await foyer.SignInAsync("sam");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await DoAsync(data, $"INSERT INTO home.exports (household_id, id, asked_by, asked_at, parts, state, taken_until, tries, size, problem) SELECT '{foyer.Home}', gen_random_uuid(), id, now(), ARRAY['mise'], 1, now() + interval '1 hour', 1, 0, '' FROM home.people WHERE name ILIKE 'sam%'");
        var exports = foyer.Front.Services.GetRequiredService<HomeExports>();
        using var home = foyer.InItsHome();
        await exports.RoundAsync(Ct);
        // Somebody has it still.
        Assert.Equal((short)1, await AskAsync(data, "SELECT state FROM home.exports"));
        await DoAsync(data, "UPDATE home.exports SET taken_until = now() - interval '1 second'");
        await exports.RoundAsync(Ct);
        Assert.Equal((short)2, await AskAsync(data, "SELECT state FROM home.exports"));
        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/settings/export/file", Ct)).StatusCode);
        // One that stopped every server that tried isn't tried for ever.
        await DoAsync(data, "UPDATE home.exports SET state = 1, tries = 3, taken_until = NULL");
        await exports.RoundAsync(Ct);
        Assert.Equal((short)3, await AskAsync(data, "SELECT state FROM home.exports"));
    }

    private static async Task DoAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> AskAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" (?:type=\"hidden\" )?value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("subject|issuer|object_?id$|secret|token|^auth$|p256dh|endpoint|_print$|^ref$|protected|password|userid", RegexOptions.IgnoreCase)]
    private static partial Regex Secret();
}
