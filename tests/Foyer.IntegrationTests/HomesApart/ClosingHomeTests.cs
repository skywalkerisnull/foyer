using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Foyer.Host.ClosingHome;
using Foyer.Host.Notifications;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>A home that's closed does nothing and loses nothing; one that's deleted leaves nothing, and takes nothing of another's with it (ADR-0028, section 11).</summary>
public sealed partial class ClosingHomeTests(Services services) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Some = ["mise", "tablinum"], All = ["mise", "prospera", "potager", "tablinum", "feeding"];
    private readonly string outside = Directory.CreateTempSubdirectory("foyer-deleted-").FullName;

    public void Dispose() => Directory.Delete(outside, true);

    private static IModule[] Of(string[] parts) => [.. parts.Select(p => (IModule)(p switch
    {
        "mise" => new Mise.Server.MiseModule(), "prospera" => new Prospera.Server.ProsperaModule(), "potager" => new Potager.PotagerModule(), "tablinum" => new Tablinum.TablinumModule(), _ => new Feeding.Module.FeedingModule(),
    }))];

    private async Task<Arrangement> StartAsync(bool split, string[] parts, string? database = null, params string[] extra) =>
        await Arrangement.StartOnAsync(database ?? await services.NewDatabaseAsync(), services, split, parts, () => Of(parts), s =>
        {
            // It writes to home.parts as the version before did, which has the installation's rows too until the releases after step 5: the tests that give that table the home would see one come back.
            if (extra.Contains("--Deleting:On=true")) foreach (var beat in s.Where(x => x.ImplementationType?.Name is "Heartbeat" or "HomeDeletingWatch").ToList()) s.Remove(beat);
        }, ["--Files:Store=database", .. extra]);

    private string[] Deleting => ["--Deleting:On=true", "--Deleting:Folder=" + outside];

    private static async Task<string?> PressAsync(HttpClient browser, string page, string address, params (string, string)[] said)
    {
        using var form = new FormUrlEncodedContent(said.Append(("__RequestVerificationToken", Token().Match(await browser.GetStringAsync(page, Ct)).Groups[1].Value)).Select(s => new KeyValuePair<string, string>(s.Item1, s.Item2)));
        using var answer = await browser.PostAsync(address, form, Ct);
        return answer.Headers.Location?.OriginalString;
    }

    private static Task<string?> CloseAsync(HttpClient browser) => PressAsync(browser, "/settings/close", "/settings/close", ("sure", "true"));

    private static async Task<string?> SentToAsync(HttpClient browser, string address) => (await browser.GetAsync(address, Ct)).Headers.Location?.OriginalString;

    [Fact]
    public async Task While_its_closed_nothing_works_but_a_copy_and_opening_it_again()
    {
        await using var foyer = await StartAsync(false, Some);
        using var sam = await foyer.SignInAsync("sam");
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        using var api = await foyer.ApiAsync("parent");
        using var helper = await foyer.AssistantAsync("parent");
        foreach (var each in (HttpClient[])[alex, robin]) await each.GetStringAsync("/people", Ct);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await DoAsync(data, "INSERT INTO home.push_devices (id, person_id, endpoint, p256dh, auth, label, enabled, is_adult, created_at, failures) SELECT gen_random_uuid(), id, 'https://push.example/' || lower(name), 'x', 'x', '', true, signed_in_as_adult, now(), 0 FROM home.people WHERE subject IS NOT NULL");
        foyer.Pushes.Sent.Clear();

        // Only an adult, in a browser, who says they're sure.
        Assert.Contains("/denied", await SentToAsync(robin, "/settings/close"), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, (await helper.PostAsync("/v1/home/closing", Json("{\"sure\":true}"), Ct)).StatusCode);
        Assert.StartsWith("/settings/close?error=", await PressAsync(sam, "/settings/close", "/settings/close"), StringComparison.Ordinal);
        Assert.Equal(foyer.Address.AbsoluteUri, await SentToAsync(alex, "/closed"));
        Assert.Equal(DBNull.Value, await AskAsync(data, "SELECT closed_at FROM home.households"));

        Assert.Equal("/closed", await CloseAsync(sam));
        await Arrangement.SettleAsync();
        Assert.Equal(DBNull.Value, await AskAsync(data, "SELECT deletes_at FROM home.households"));

        // The other adults are told, and nobody else.
        var told = Assert.Single(foyer.Pushes.Sent, s => s.Notice.Path == "/closed");
        Assert.EndsWith("alex", told.Endpoint, StringComparison.Ordinal);
        Assert.EndsWith("You can open it again.", told.Notice.Body, StringComparison.Ordinal);

        foreach (var each in (HttpClient[])[sam, alex, robin])
            foreach (var address in (string[])["/", "/people", "/mise/", "/tablinum/", "/setup", "/settings/close", "/assistants"]) Assert.Equal("/closed", await SentToAsync(each, address));
        foreach (var address in (string[])["/v1/people", "/mise/v1/recipes", "/v1/setup"]) Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync(address, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await helper.PostAsync("/mcp", Json("{}"), Ct)).StatusCode);
        // What a phone did offline stays on it until the home is open again.
        using var sent = new HttpRequestMessage(HttpMethod.Post, "/mise/pantry/add") { Content = new FormUrlEncodedContent([]), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } };
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await sam.SendAsync(sent, Ct)).StatusCode);

        // Nobody is told anything of the home's.
        using (foyer.InItsHome())
        {
            await using var scope = foyer.Front.Services.CreateAsyncScope();
            var notifier = scope.ServiceProvider.GetRequiredService<Notifier>();
            var kind = new NotificationKind("test", "Test", "");
            Assert.Empty(await notifier.ListenersAsync("mise", kind, Ct));
            var subject = (string)(await AskAsync(data, "SELECT subject FROM home.people WHERE name ILIKE 'alex%'"))!;
            Assert.False(await notifier.SendOnceAsync("mise", kind, subject, "x", DateTimeOffset.UtcNow, new Notice("x", "x", "/mise/", "x"), Ct));
        }

        // Whoever comes to sign in can, and is then told.
        using var late = await foyer.SignInAsync("alex");
        Assert.Equal("/closed", await SentToAsync(late, "/"));

        var page = await alex.GetStringAsync("/closed", Ct);
        Assert.Contains("closed it on", page, StringComparison.Ordinal);
        Assert.Contains("/closed/open", page, StringComparison.Ordinal);

        // Nothing's offered that would only come back here.
        foreach (var open in (string[])[page, await alex.GetStringAsync("/settings/export", Ct)])
        {
            Assert.DoesNotContain("class=\"tabs\"", open, StringComparison.Ordinal);
            Assert.DoesNotContain("href=\"/setup\"", open, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("href=\"/mise", page, StringComparison.Ordinal);
        Assert.DoesNotContain("/closed/open", await robin.GetStringAsync("/closed", Ct), StringComparison.Ordinal);
        Assert.Contains("/denied", (await robin.PostAsync("/closed/open", new FormUrlEncodedContent([]), Ct)).Headers.Location?.OriginalString ?? "/denied", StringComparison.Ordinal);

        // A copy of everything can still be had.
        Assert.Equal("/settings/export", await PressAsync(alex, "/settings/export", "/settings/export/start"));
        var file = HttpStatusCode.NotFound;
        for (var i = 0; i < 300 && file != HttpStatusCode.OK; i++)
        {
            file = (await alex.GetAsync("/settings/export/file", Ct)).StatusCode;
            await Task.Delay(100, Ct);
        }

        Assert.Equal(HttpStatusCode.OK, file);

        // Any adult opens it, and it's as it was.
        Assert.Equal("/", await PressAsync(alex, "/closed", "/closed/open"));
        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/people", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/v1/people", Ct)).StatusCode);
        Assert.Equal(DBNull.Value, await AskAsync(data, "SELECT coalesce(closed_at, deletes_at) FROM home.households"));
    }

    [Fact]
    public async Task One_thats_closed_while_homes_arent_deleted_is_told_its_kept_and_is_when_thats_turned_on()
    {
        var database = await services.NewDatabaseAsync();
        await using (var foyer = await StartAsync(false, Some, database))
        {
            using var sam = await foyer.SignInAsync("sam");
            var page = WebUtility.HtmlDecode(await sam.GetStringAsync("/settings/close", Ct));
            Assert.Contains("It’s kept.", page, StringComparison.Ordinal);
            Assert.DoesNotContain("deleted", page, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("/closed", await CloseAsync(sam));
            await KeptAsync(sam);
        }

        await using (var foyer = await StartAsync(false, Some, database, Deleting))
        {
            using var sam = await foyer.SignInAsync("sam");
            await KeptAsync(sam);
            await using var data = NpgsqlDataSource.Create(database);
            await GiveTheHomeAsync(data, foyer.Home);
            await DoAsync(data, "UPDATE home.households SET closed_at = now() - interval '2 years'");
            await foyer.Front.Services.GetRequiredService<HomeDeleting>().RoundAsync(Ct);
            Assert.Equal(0L, await AskAsync(data, "SELECT count(*) FROM home.deleted_homes"));
            Assert.Equal("/", await PressAsync(sam, "/closed", "/closed/open"));
        }

        static async Task KeptAsync(HttpClient who)
        {
            var page = WebUtility.HtmlDecode(await who.GetStringAsync("/closed", Ct));
            Assert.Contains("Everything is still here, and it’s kept.", page, StringComparison.Ordinal);
            Assert.DoesNotContain("deleted", page, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Until step 6 is done in every part, and what's both is split, there's always a table that can't say whose its rows are. So nothing can be deleted yet.</summary>
    [Fact]
    public async Task With_one_table_that_doesnt_say_whose_its_rows_are_nothing_is_deleted_anywhere()
    {
        await using var foyer = await StartAsync(false, Some, null, Deleting);
        using var sam = await foyer.SignInAsync("sam");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await GiveTheHomeAsync(data, foyer.Home);
        await DoAsync(data, "ALTER TABLE tablinum.rooms DROP COLUMN household_id CASCADE");
        await CloseAsync(sam);
        await DoAsync(data, "UPDATE home.households SET deletes_at = now() - interval '1 minute'");
        var before = await CountsAsync(data, foyer.Home);

        var deleting = foyer.Front.Services.GetRequiredService<HomeDeleting>();
        Assert.Equal("tablinum has tables that don't say whose their rows are: rooms.", Assert.Single(await deleting.WhyNotAsync(foyer.Home, Ct)));
        await deleting.RoundAsync(Ct);
        Assert.Equal(0L, await AskAsync(data, "SELECT count(*) FROM home.deleted_homes"));
        Assert.Empty(Directory.GetFiles(outside, "*", SearchOption.AllDirectories));
        Assert.Equal(before, await CountsAsync(data, foyer.Home));
        // Nor with copies of a part's tables beside them, or records of a part that isn't running here.
        await DoAsync(data, "ALTER TABLE tablinum.rooms ADD household_id uuid; CREATE SCHEMA mise_kept_x; CREATE SCHEMA other; CREATE TABLE other.things AS SELECT '" + foyer.Home + "'::uuid AS household_id");
        Assert.Equal(["mise keeps 1 copy of its tables that nothing says the home of.", "other has records of it, and isn't running here."], await deleting.WhyNotAsync(foyer.Home, Ct));

        // It's still closed, and can still be opened.
        Assert.Equal("/", await PressAsync(sam, "/closed", "/closed/open"));
    }

    [Theory, InlineData(false), InlineData(true)]
    [Setting("home.closed_kept")]
    public async Task Once_its_days_are_up_nothing_of_it_is_left_in_any_table_or_file(bool split)
    {
        var parts = split ? Some : All;
        await using var foyer = await StartAsync(split, parts, null, [.. Deleting, "--Home:ClosedKept=45"]);
        using var sam = await foyer.SignInAsync("sam");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var home = foyer.Home;
        await GiveTheHomeAsync(data, home);
        Assert.Contains("After 45 days it’s deleted for good", System.Net.WebUtility.HtmlDecode(await sam.GetStringAsync("/settings/close", Ct)), StringComparison.Ordinal);
        await CloseAsync(sam);
        Assert.Equal(45.0, Convert.ToDouble(await AskAsync(data, "SELECT extract(epoch FROM deletes_at - closed_at) / 86400 FROM home.households"), null), 3);
        await Planted.InAsync(data, home, await TablesAsync(data), Values, Ct);
        var photo = (Guid)(await AskAsync(data, "SELECT id FROM mise.recipe_photos"))!;
        using (foyer.InItsHome()) await foyer.Of("mise").Services.GetRequiredKeyedService<IFiles>("mise").PutAsync($"recipe-photos/{photo}/large.jpg", new MemoryStream("zqphoto"u8.ToArray()), "image/jpeg", Ct);
        var deleting = foyer.Front.Services.GetRequiredService<HomeDeleting>();

        // Not a minute before.
        await deleting.RoundAsync(Ct);
        Assert.Equal(0L, await AskAsync(data, "SELECT count(*) FROM home.deleted_homes"));
        Assert.True((await CountsAsync(data, home)).Count > 30);

        await DoAsync(data, "UPDATE home.households SET deletes_at = now() - interval '1 minute'");
        await deleting.RoundAsync(Ct);
        Assert.Empty(await CountsAsync(data, home));
        Assert.Equal(0L, await AskAsync(data, "SELECT (SELECT count(*) FROM home.households) + (SELECT count(*) FROM home.files WHERE name LIKE 'mise/%' OR name LIKE 'home/%')"));
        Assert.Equal(home, await AskAsync(data, "SELECT home FROM home.deleted_homes"));
        // Outside there's its id and the time, and nothing else.
        var mark = Assert.Single(Directory.GetFiles(outside, "*", SearchOption.AllDirectories));
        Assert.NotNull(DeletedMarks.Read(Path.GetRelativePath(outside, mark)));
        Assert.Matches(@"^20\d\d-[0-9T:.-]+Z$", await File.ReadAllTextAsync(mark, Ct));

        // Whoever was in it is told, and can't open it.
        Assert.Equal("/closed", await SentToAsync(sam, "/"));
        Assert.Contains("This home was deleted", await sam.GetStringAsync("/closed", Ct), StringComparison.Ordinal);
        Assert.Equal("/closed", await SentToAsync(sam, "/settings/export"));
        Assert.Empty(await CountsAsync(data, home));
        await deleting.RoundAsync(Ct);
    }

    [Fact]
    public async Task Another_homes_rows_are_the_same_as_before()
    {
        await using var foyer = await StartAsync(false, All, null, Deleting);
        using var sam = await foyer.SignInAsync("sam");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var (home, other) = (foyer.Home, Guid.NewGuid());
        await GiveTheHomeAsync(data, home);
        await CloseAsync(sam);
        var tables = await TablesAsync(data);
        await Planted.InAsync(data, other, tables, Values, Ct);
        await DoAsync(data, $"INSERT INTO home.households (id, name, created_at) VALUES ('{other}', 'Another', now())");
        await DoAsync(data, $"UPDATE home.households SET deletes_at = now() - interval '1 minute' WHERE id = '{home}'");
        var before = await PrintsAsync(data, tables, other);
        Assert.Equal(tables.Count, before.Count);
        Assert.True((await CountsAsync(data, home)).Count > 10);

        await foyer.Front.Services.GetRequiredService<HomeDeleting>().RoundAsync(Ct);
        Assert.Empty(await CountsAsync(data, home));
        var after = await PrintsAsync(data, tables, other);
        // Prospera's count of what has changed moves for every home at once, until its share of step 6 gives each its own (Whose.Triggers).
        Assert.Empty(before.Where(b => b.Key != "prospera.household_version" && after.GetValueOrDefault(b.Key) != b.Value).Select(b => b.Key));
        Assert.Equal(other, await AskAsync(data, "SELECT id FROM home.households"));
    }

    [Fact]
    public async Task With_many_homes_there_has_to_be_a_place_outside_the_database()
    {
        await using var foyer = await StartAsync(false, [], null, "--Deleting:On=true");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await GiveTheHomeAsync(data, foyer.Home);
        var deleting = foyer.Front.Services.GetRequiredService<HomeDeleting>();
        Assert.Empty(await deleting.WhyNotAsync(foyer.Home, Ct));
        await DoAsync(data, "INSERT INTO home.households (id, name, created_at) VALUES (gen_random_uuid(), 'Another', now())");
        Assert.Contains("no place outside the database", Assert.Single(await deleting.WhyNotAsync(foyer.Home, Ct)), StringComparison.Ordinal);
    }

    /// <summary>As a backup from before it was deleted would be put back: the home is there, and only the place outside knows.</summary>
    [Fact]
    public async Task A_home_that_comes_back_with_a_backup_is_deleted_again_before_anybody_is_answered()
    {
        var database = await services.NewDatabaseAsync();
        Guid home;
        await using var data = NpgsqlDataSource.Create(database);
        await using (var before = await StartAsync(false, [], database))
        {
            home = before.Home;
            using var sam = await before.SignInAsync("sam");
            Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/people", Ct)).StatusCode);
            await GiveTheHomeAsync(data, home);
        }

        var at = new DateTimeOffset(2027, 2, 1, 3, 0, 0, TimeSpan.Zero);
        var file = Path.Combine(outside, DeletedMarks.NameOf(home, at));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "2027-02-01T03:00:00Z", Ct);

        // Where that place is named and isn't there, Foyer doesn't start: it can't tell.
        Assert.Contains("which homes are deleted", (await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(false, [], database, "--Deleting:Folder=" + outside + "-gone"))).Message, StringComparison.Ordinal);
        Assert.NotEmpty(await CountsAsync(data, home));

        // Turned off, it's shut and nothing of it goes.
        await using (var off = await StartAsync(false, [], database, "--Deleting:Folder=" + outside))
        {
            using var sam = await off.SignInAsync("sam");
            Assert.Equal("/closed", await SentToAsync(sam, "/people"));
            Assert.Contains("This home was deleted", await sam.GetStringAsync("/closed", Ct), StringComparison.Ordinal);
            Assert.NotEmpty(await CountsAsync(data, home));
        }

        Assert.Contains("Start Foyer once more", (await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(false, [], database, Deleting))).Message, StringComparison.Ordinal);
        Assert.Empty(await CountsAsync(data, home));
        await using var after = await StartAsync(false, [], database, Deleting);
        Assert.NotEqual(home, after.Home);
        using var again = await after.SignInAsync("sam");
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/people", Ct)).StatusCode);

        // And a mark that only the database has is put outside too.
        var lost = Guid.NewGuid();
        await DoAsync(data, $"INSERT INTO home.deleted_homes (home, at) VALUES ('{lost}', now())");
        await after.Front.Services.GetRequiredService<HomeDeleting>().AtStartAsync(Ct);
        Assert.Single(Directory.GetFiles(Path.Combine(outside, lost.ToString())));
    }

    private sealed class NotesDbContext(DbContextOptions<NotesDbContext> options) : PartDbContext(options)
    {
        protected override void OnPartModelCreating(ModelBuilder model)
        {
        }
    }

    /// <summary>Keys as the parts have them: to another table, to itself, in a ring; more rows than go at once; and a table that's written to as the others are emptied.</summary>
    [Fact]
    public async Task It_goes_by_the_databases_own_keys()
    {
        await using var data = NpgsqlDataSource.Create(await services.NewDatabaseAsync());
        await DoAsync(data, """
            CREATE SCHEMA notes;
            CREATE TABLE notes.counts (household_id uuid, n int);
            CREATE TABLE notes.books (household_id uuid, id int PRIMARY KEY, first_page int);
            CREATE TABLE notes.pages (household_id uuid, id int PRIMARY KEY, book int NOT NULL REFERENCES notes.books ON DELETE RESTRICT, after int REFERENCES notes.pages ON DELETE RESTRICT);
            ALTER TABLE notes.books ADD FOREIGN KEY (first_page) REFERENCES notes.pages;
            CREATE TABLE notes.a_words (household_id uuid, id int PRIMARY KEY, page int NOT NULL REFERENCES notes.pages);
            CREATE FUNCTION notes.count() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN INSERT INTO notes.counts VALUES (OLD.household_id, 1); RETURN OLD; END';
            CREATE TRIGGER counting AFTER DELETE ON notes.books FOR EACH ROW EXECUTE FUNCTION notes.count();
            """);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        foreach (var (home, from) in new[] { (a, 0), (b, 10_000) })
        {
            await DoAsync(data, $"""
                INSERT INTO notes.books SELECT '{home}', {from} + i FROM generate_series(1, 3) i;
                INSERT INTO notes.pages SELECT '{home}', {from} + i, {from} + 1 + i % 3, CASE WHEN i > 1 THEN {from} + i - 1 END FROM generate_series(1, 2100) i;
                UPDATE notes.books SET first_page = id WHERE household_id = '{home}';
                INSERT INTO notes.a_words SELECT '{home}', {from} + i, {from} + 1 + i % 2100 FROM generate_series(1, 2500) i;
                """);
        }

        await using var made = new ServiceCollection().AddLogging().AddSingleton(data).AddModuleDatabase<NotesDbContext>("notes").BuildServiceProvider();
        using (CurrentHome.Be(a))
        {
            await using var scope = made.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NotesDbContext>();
            Assert.Empty(await HomesRows.LookAsync(db, "notes", Ct));
            // The three that were counted as the books went are deleted too.
            Assert.Equal(3 + 2100 + 2500 + 3, await HomesRows.DeleteAsync(db, "notes", Ct));
            Assert.Empty(await HomesRows.LeftAsync(db, Ct));
        }

        Assert.Equal(3L + 2100 + 2500, await AskAsync(data, "SELECT (SELECT count(*) FROM notes.books) + (SELECT count(*) FROM notes.pages) + (SELECT count(*) FROM notes.a_words)"));
    }

    private static readonly Dictionary<string, string> Values = new()
    {
        ["home.setting_values.level"] = "4", ["home.setting_changes.level"] = "4", ["home.settings_version.id"] = "9", ["prospera.account_numbers.key_id"] = "99",
    };

    /// <summary>Every table that isn't the installation's, but for where what's planted would do something.</summary>
    private static async Task<List<string>> TablesAsync(NpgsqlDataSource data) =>
        [.. (await Catalogue.ReadAsync(data, "('home', 'mise', 'prospera', 'potager', 'tablinum', 'feeding')")).Tables.Where(t => !Whose.Installations.ContainsKey(t) && t != "home.exports")];

    /// <summary>As step 6 will have left every table, in those it hasn't come to yet.</summary>
    private static async Task GiveTheHomeAsync(NpgsqlDataSource data, Guid home)
    {
        foreach (var table in await TablesAsync(data)) await DoAsync(data, $"ALTER TABLE {Planted.Quoted(table)} ADD COLUMN IF NOT EXISTS household_id uuid NOT NULL DEFAULT '{home}'");
    }

    /// <summary>The tables with rows of a home's, by the database, and how many.</summary>
    private static async Task<Dictionary<string, long>> CountsAsync(NpgsqlDataSource data, Guid home)
    {
        Dictionary<string, long> rows = [];
        List<string> tables = [];
        await using (var ask = data.CreateCommand("SELECT table_schema || '.' || table_name FROM information_schema.columns WHERE column_name = 'household_id'"))
        await using (var read = await ask.ExecuteReaderAsync(Ct))
            while (await read.ReadAsync(Ct)) tables.Add(read.GetString(0));
        foreach (var table in tables) if (await AskAsync(data, $"SELECT count(*) FROM {Planted.Quoted(table)} WHERE household_id = '{home}'") is long and > 0 and var count) rows[table] = count;
        return rows;
    }

    private static async Task<Dictionary<string, string>> PrintsAsync(NpgsqlDataSource data, IEnumerable<string> tables, Guid home)
    {
        Dictionary<string, string> prints = [];
        foreach (var table in tables) if (await AskAsync(data, $"SELECT md5(string_agg(t::text, '|' ORDER BY t::text)) FROM {Planted.Quoted(table)} t WHERE household_id = '{home}'") is string print) prints[table] = print;
        return prints;
    }

    private static StringContent Json(string of) => new(of, Encoding.UTF8, "application/json");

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
}
