using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Foyer.Chores;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0019: what's chosen at each level, in every container, and nobody's choice from the version before lost. How a value is worked out is the unit tests'.</summary>
public sealed class SettingsCascadeTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Rota = ChoresPart.Rota;

    private Task<Arrangement> StartAsync(bool split = true, params string[] extra) => Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart()], null, extra);

    private static HouseholdSettings Writer(Arrangement foyer) => foyer.Front.Services.GetRequiredService<HouseholdSettings>();
    private static SettingsReader Reader(Arrangement foyer, string part) => foyer.Of(part).Services.GetRequiredService<SettingsReader>();
    private static Setting Of(Arrangement foyer, string id) => foyer.Front.Services.GetRequiredService<ModuleSet>().Settings.Single(s => s.Setting.Id == id).Setting;

    /// <summary>One who runs Foyer too.</summary>
    private static Asker Adult(Guid? id) => new(Standing.Adult, Runs: true, IsAssistant: false, new HashSet<string>(), id);

    private static async Task UntilAsync(Func<bool> right)
    {
        for (var i = 0; i < 60 && !right(); i++) await Task.Delay(100, Ct);
        Assert.True(right());
    }

    private static async Task<object?> AskAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var command = data.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct) is var said && said is DBNull ? null : said;
    }

    private static async Task<Guid> IdAsync(Arrangement foyer, string subject) => (Guid)(await AskAsync(foyer, $"SELECT id FROM home.people WHERE subject = '{subject}'"))!;

    /// <summary>As the version before left it: only its own tables have anything. Each part then starts with this one.</summary>
    [Fact]
    public async Task What_was_chosen_before_is_all_there()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        await foyer.StopOneAsync("alpha");
        // Counting comes to just the version the front has seen, of tables that are gone: it isn't to think there's no news.
        // The version first, as the front does when it looks: otherwise each can wait for the other.
        await AskAsync(foyer, $"""
            TRUNCATE home.settings_version, home.setting_values, home.setting_changes;
            INSERT INTO home.settings_version (id, version, began) VALUES (1, {Reader(foyer, "foyer").Kept.Mark.Home - 1}, gen_random_uuid());
            UPDATE home.settings SET value = '6', changed_by = (SELECT id FROM home.people WHERE subject = 'alex'), changed_at = '2026-12-01T08:00Z' WHERE id = 'alpha.seats';
            INSERT INTO home.settings (id, value, changed_by, changed_at) SELECT 'alpha.seats', '6', id, '2026-12-01T08:00Z' FROM home.people WHERE subject = 'alex' ON CONFLICT DO NOTHING;
            INSERT INTO home.feature_choices (feature, subject, on_, changed_at) VALUES ('chores.rota', '1', false, now());
            INSERT INTO home.notification_choices (person_id, kind, enabled, lead_days, lead_time, updated_at) SELECT id, 'alpha.dinner', false, 3, '18:30', now() FROM home.people WHERE subject = 'child-robin';
            UPDATE home.people SET time_zone = 'Australia/Perth' WHERE subject = 'alex'
            """);
        await foyer.StartOneAsync("alpha");
        foreach (var part in new[] { "foyer", "alpha", "chores" })
        {
            var reader = Reader(foyer, part);
            await UntilAsync(() => reader.Work(Of(foyer, "alpha.seats"), Whom.Home).Value == "6");
            Assert.Equal("false", reader.Work(Of(foyer, Rota), Whom.For("1")).Value);
            Assert.Equal("true", reader.Work(Of(foyer, Rota), Whom.For("2")).Value);
            Assert.Equal(("false", "3", "18:30"), (reader.Work(Of(foyer, "alpha.dinner.on"), Whom.Person("child-robin")).Value, reader.Work(Of(foyer, "alpha.dinner.days_ahead"), Whom.Person("child-robin")).Value, reader.Work(Of(foyer, "alpha.dinner.at"), Whom.Person("child-robin")).Value));
            Assert.Equal("true", reader.Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")).Value);
            Assert.Equal("Australia/Perth", reader.Work(HomeSettings.TimeZone, Whom.Person("alex")).Value);
            Assert.Equal("Australia/Brisbane", reader.Work(HomeSettings.TimeZone, Whom.Home).Value);
        }

        // With who and when, where that was known.
        Assert.Equal(true, await AskAsync(foyer, "SELECT c.at = '2026-12-01T08:00Z' AND p.subject = 'alex' AND c.value_before IS NULL AND c.value = '6' FROM home.setting_changes c JOIN home.people p ON p.id = c.changed_by WHERE c.setting = 'alpha.seats'"));
        var changes = await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes");
        // Once.
        await foyer.StopOneAsync("alpha");
        await foyer.StartOneAsync("alpha");
        Assert.Equal(changes, await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes"));
    }

    /// <summary>Going back a version finds each choice where that one looks, and what's then chosen there is in use when this one is back.</summary>
    [Fact]
    public async Task The_version_before_finds_everything_and_its_changes_are_kept()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        var me = await IdAsync(foyer, "alex");
        await Writer(foyer).WriteAsync(
        [
            SettingChange.Value("alpha.seats", From.Household, "6"), SettingChange.Value(Rota, From.Subject, "false", subject: "1"), SettingChange.Value("home.time_zone", From.Person, "Australia/Perth", me),
            SettingChange.Value("alpha.dinner.at", From.Person, "18:30", me),
        ], Adult(me), Ct);
        Assert.Equal("6", await AskAsync(foyer, "SELECT value FROM home.settings WHERE id = 'alpha.seats'"));
        Assert.Equal("chores.rota 1 false", await AskAsync(foyer, "SELECT concat_ws(' ', feature, subject, on_::text) FROM home.feature_choices"));
        Assert.Equal("Australia/Perth", await AskAsync(foyer, "SELECT time_zone FROM home.people WHERE subject = 'alex'"));
        // On, since that one always says; the days left for its own usual.
        Assert.Equal("alpha.dinner true  18:30:00", await AskAsync(foyer, "SELECT concat(kind, ' ', enabled::text, ' ', lead_days, ' ', lead_time) FROM home.notification_choices"));

        // What's usual for the home changing meanwhile makes none of it a choice of theirs.
        await Writer(foyer).WriteAsync([SettingChange.Value("alpha.dinner.on", From.Household, "false")], Adult(me), Ct);
        await foyer.StopOneAsync("chores");
        await foyer.StartOneAsync("chores");
        Assert.Equal(("false", From.Household), Reader(foyer, "foyer").Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")) is var usual ? (usual.Value, usual.Of) : default);
        await Writer(foyer).WriteAsync([SettingChange.Value("alpha.dinner.on", From.Household, null)], Adult(me), Ct);
        Assert.Equal(From.Usual, Reader(foyer, "foyer").Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")).Of);

        await foyer.StopOneAsync("chores");
        await AskAsync(foyer, """
            UPDATE home.settings SET value = NULL WHERE id = 'alpha.seats'; DELETE FROM home.feature_choices; UPDATE home.people SET time_zone = 'Asia/Tokyo' WHERE subject = 'alex';
            UPDATE home.notification_choices SET enabled = false
            """);
        await foyer.StartOneAsync("chores");
        var reader = Reader(foyer, "alpha");
        await UntilAsync(() => reader.Work(HomeSettings.TimeZone, Whom.Person("alex")).Value == "Asia/Tokyo");
        Assert.Equal(("4", "true", "false", "18:30"), (reader.Work(Of(foyer, "alpha.seats"), Whom.Home).Value, reader.Work(Of(foyer, Rota), Whom.For("1")).Value, reader.Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")).Value, reader.Work(Of(foyer, "alpha.dinner.at"), Whom.Person("alex")).Value));
    }

    /// <summary>Half way through a deploy: an older container is told, and those of this version hear of it without starting again. What's then said here isn't undone by it.</summary>
    [Fact]
    public async Task What_an_older_container_is_told_is_heard()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        var me = await IdAsync(foyer, "alex");
        await AskAsync(foyer, """
            INSERT INTO home.settings (id, value, changed_by, changed_at) SELECT 'alpha.seats', '6', id, now() FROM home.people WHERE subject = 'alex';
            INSERT INTO home.feature_choices (feature, subject, on_, changed_at) VALUES ('chores.rota', '1', false, now());
            INSERT INTO home.notification_choices (person_id, kind, enabled, updated_at) SELECT id, 'alpha.dinner', false, now() FROM home.people WHERE subject = 'alex'
            """);
        foreach (var part in new[] { "foyer", "alpha", "chores" })
        {
            var reader = Reader(foyer, part);
            await UntilAsync(() => reader.Work(Of(foyer, "alpha.seats"), Whom.Home).Value == "6");
            Assert.Equal(("false", "false"), (reader.Work(Of(foyer, Rota), Whom.For("1")).Value, reader.Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")).Value));
        }

        // Three containers heard it, and it's in the history once.
        Assert.Equal(1L, await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes WHERE setting = 'alpha.seats'"));
        // Told otherwise in the older one, and the same as before in this one a moment later, by somebody who can't have seen it: the last that was said holds.
        await AskAsync(foyer, "UPDATE home.settings SET value = '9' WHERE id = 'alpha.seats'");
        await Writer(foyer).WriteAsync([SettingChange.Value("alpha.seats", From.Household, "6")], Adult(me), Ct);
        await Task.Delay(2500, Ct);
        Assert.Equal(("6", "6"), (await AskAsync(foyer, "SELECT value FROM home.settings WHERE id = 'alpha.seats'"), Reader(foyer, "alpha").Work(Of(foyer, "alpha.seats"), Whom.Home).Value));
        Assert.Equal("none 6, 6 9, 9 6", await AskAsync(foyer, "SELECT string_agg(coalesce(value_before, 'none') || ' ' || coalesce(value, 'none'), ', ' ORDER BY id) FROM home.setting_changes WHERE setting = 'alpha.seats'"));
        // Off in the older one, and at once something else here that's kept in the same row there: off it stays.
        await Writer(foyer).WriteAsync([SettingChange.Value("alpha.dinner.on", From.Person, "true", me)], Adult(me), Ct);
        await AskAsync(foyer, "UPDATE home.notification_choices SET enabled = false WHERE kind = 'alpha.dinner'");
        await Writer(foyer).WriteAsync([SettingChange.Value("alpha.dinner" + NotificationSettings.Days, From.Person, "3", me)], Adult(me), Ct);
        Assert.Equal((false, "false"), (await AskAsync(foyer, "SELECT enabled FROM home.notification_choices WHERE kind = 'alpha.dinner'"), Reader(foyer, "foyer").Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")).Value));
        await UntilAsync(() => Reader(foyer, "alpha").Work(Of(foyer, "alpha.dinner" + NotificationSettings.Days), Whom.Person("alex")).Value == "3");
        Assert.Equal("false", Reader(foyer, "alpha").Work(Of(foyer, "alpha.dinner.on"), Whom.Person("alex")).Value);
    }

    /// <summary>A setting only for those with one of its part's permissions, changed at Foyer's own address, which is in no part.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task One_that_needs_a_permission_is_for_whoever_has_it(bool split)
    {
        var info = new ChoresPart().Info with { Settings = [Setting.Number("chores.most", "Chores:Most", "Most jobs", "For each child in a day.", 3, 1, 9) with { Needs = "chores.change" }] };
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart { Info = info }], null);
        using var parent = await foyer.ApiAsync("parent");
        async Task<HttpStatusCode> SetAsync(string value) => (await parent.PutAsJsonAsync("/v1/settings/chores.most", new { value }, Ct)).StatusCode;
        Assert.Equal(HttpStatusCode.OK, await SetAsync("5"));
        using var alex = await foyer.SignInAsync("alex");
        var alexs = (await parent.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "alex").GetProperty("id").GetString();
        var id = (await parent.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString();
        foreach (var one in new[] { alexs, id }) (await parent.PatchAsJsonAsync($"/v1/people/{one}/access", new { changes = new Dictionary<string, bool> { ["chores.change"] = false } }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync("6"));
        await UntilAsync(() => Reader(foyer, "chores").Work(Of(foyer, "chores.most"), Whom.Home).Value == "5");
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.PostAsJsonAsync("/v1/settings/chores.most:reset", new { }, Ct)).StatusCode);

        // The page tells it and has nothing to change it with. Sent all the same, it says why not.
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps/chores", Ct));
        Assert.Contains("“Change the rota”", page);
        Assert.DoesNotContain("chores.most-value", page);
        Assert.Contains("You aren't allowed to change that", WebUtility.HtmlDecode(await PostAsync(alex, "/settings/value", ("id", "chores.most"), ("value", "6"))));
        Assert.Contains("chores.most-value", await (await foyer.SignInAsync("gran")).GetStringAsync("/settings/apps/chores", Ct));
    }

    /// <summary>Turned off for the home, and then fixed on in the server's files: still off, still the home's to put back. Fixed off, there's nothing to choose.</summary>
    [Fact]
    public async Task Fixed_on_the_homes_off_holds_and_is_put_back()
    {
        await using var before = await StartAsync(split: false);
        using (var alex = await before.SignInAsync("alex")) await PostAsync(alex, "/settings/value", ("id", Rota), ("value", "false"));
        await using var foyer = await Arrangement.StartOnAsync(before.Database, services, split: false, ["alpha", "chores"], () => [new Alpha(), new ChoresPart()], null, "--Foyer:Fixed=" + Rota);
        using var parent = await foyer.ApiAsync("parent");
        async Task<(string?, bool, bool)> NowAsync()
        {
            var s = (await parent.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == Rota);
            return (s.GetProperty("value").GetString(), s.TryGetProperty("fixed", out var f) && f.GetBoolean(), s.TryGetProperty("yoursToChange", out var y) && y.GetBoolean());
        }

        Assert.Equal(("false", true, true), await NowAsync());
        using var again = await foyer.SignInAsync("alex");
        await PostAsync(again, "/settings/reset", ("id", Rota), ("seen", "false"));
        Assert.Equal(("true", true, true), await NowAsync());
        // From a page opened before this version, and one with nobody in it is never the home's.
        await PostAsync(again, "/settings/feature", ("id", Rota), ("subject", ""), ("on", "false"));
        Assert.Equal("true", (await NowAsync()).Item1);
        await PostAsync(again, "/settings/feature", ("id", Rota), ("on", "false"));
        Assert.Equal("false", (await NowAsync()).Item1);
    }

    /// <summary>One that isn't on or off, chosen for one child: over the home's, in every container, told in the history by name and put back to the home's.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task One_child_may_have_another_than_the_home(bool split)
    {
        var info = new ChoresPart().Info with { Settings = [Setting.Number("chores.most", "Chores:Most", "Most jobs", "In a day.", 3, 1, 9) with { Lowest = SettingLevel.Subject }, Setting.Number("chores.breaks", "Chores:Breaks", "Breaks", "In a day.", 1, 0, 9)] };
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart { Info = info }], null);
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        string For(string child) => Reader(foyer, "chores").Work(Of(foyer, "chores.most"), Whom.For(child)).Value;
        Assert.Contains("Most jobs for Robin", await alex.GetStringAsync("/settings/apps/chores", Ct));
        Assert.Contains("Saved.", await PostAsync(alex, "/settings/value", ("id", "chores.most"), ("subject", "1"), ("value", "5")));
        (await parent.PutAsJsonAsync("/v1/settings/chores.most", new { value = "4" }, Ct)).EnsureSuccessStatusCode();
        await UntilAsync(() => (For("1"), For("2")) == ("5", "4"));
        async Task<HttpStatusCode> SetAsync(string id, object change) => (await parent.PutAsJsonAsync("/v1/settings/" + id, change, Ct)).StatusCode;
        foreach (var nobody in new[] { "9", "" }) Assert.Equal(HttpStatusCode.NotFound, await SetAsync("chores.most", new { value = "5", subject = nobody }));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync("chores.breaks", new { value = "2", subject = "1" }));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync("chores.most", new { value = "10", subject = "1" }));
        // Chosen again since the page was opened, it's left.
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync("/v1/settings/chores.most:reset", new { chosen = "6", subject = "1" }, Ct)).StatusCode);
        await PostAsync(alex, "/settings/reset", ("id", "chores.most"), ("subject", "1"), ("seen", "5"));
        await UntilAsync(() => For("1") == "4");
        var told = (await parent.GetFromJsonAsync<JsonElement>("/v1/setting-changes?id=chores.most", Ct)).GetProperty("changes").EnumerateArray().Where(c => c.GetProperty("subject").GetString() == "Robin").ToList();
        Assert.Equal(2, told.Count);
    }

    /// <summary>A permission nobody has to begin with isn't had by an adult through a setting that needs it, whatever an older version said of the setting, or its part closed and opened again.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task One_that_starts_off_stays_off_until_its_given(bool split)
    {
        var info = new ChoresPart().Info;
        info = info with
        {
            Permissions = [.. info.Permissions!, new("chores.wipe", "Wipe the rota", "For good.", StartsOff: true)],
            Settings = [Setting.Number("chores.most", "Chores:Most", "Most jobs", "For each child in a day.", 3, 1, 9) with { Needs = "chores.wipe" }],
        };
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart { Info = info }], null);
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        async Task<HttpStatusCode> SetAsync(string value) => (await parent.PutAsJsonAsync("/v1/settings/chores.most", new { value }, Ct)).StatusCode;
        async Task<long> YesesAsync() => (long)(await AskAsync(foyer, "SELECT count(*) FROM home.person_access WHERE what = 'chores.wipe'"))!;
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync("5"));

        // An older version was told, and that's taken up with its line in the history. It gives nobody the permission.
        await AskAsync(foyer, "INSERT INTO home.settings (id, value, changed_at) VALUES ('chores.most', '6', now())");
        await UntilAsync(() => Reader(foyer, "chores").Work(Of(foyer, "chores.most"), Whom.Home).Value == "6");
        // Closed to all but those let in, everyone who could open it keeps the part and is given nothing more.
        foreach (var who in new object[] { new { on = false }, new { on = true, letInOnly = true }, new { on = true, letInOnly = false } }) (await parent.PutAsJsonAsync("/v1/parts/chores", who, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal((0L, HttpStatusCode.Forbidden), (await YesesAsync(), await SetAsync("5")));
        Assert.Equal(HttpStatusCode.Forbidden, (await parent.PostAsJsonAsync("/v1/settings/chores.most:reset", new { }, Ct)).StatusCode);
        Assert.Contains("“Wipe the rota”", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps/chores", Ct)));

        // Given, it's theirs alone.
        var id = (await parent.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString();
        (await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["chores.wipe"] = true } }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal((1L, HttpStatusCode.OK), (await YesesAsync(), await SetAsync("5")));
        Assert.DoesNotContain("chores.most-value", await alex.GetStringAsync("/settings/apps/chores", Ct));
        Assert.DoesNotContain("Wipe", await parent.GetStringAsync("/v1/setting-changes", Ct));
    }

    /// <summary>Without the menus, which have links of their own.</summary>
    private static string MainOf(string page) => page[page.IndexOf("<main", StringComparison.Ordinal)..];

    /// <summary>The page that comes back.</summary>
    private static async Task<string> PostAsync(HttpClient who, string to, params (string, string)[] fields)
    {
        var token = System.Text.RegularExpressions.Regex.Match(await who.GetStringAsync("/settings", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var answer = await who.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
        return answer.Headers.Location is { } there ? await who.GetStringAsync(there, Ct) : await answer.Content.ReadAsStringAsync(Ct);
    }

    /// <summary>Changed, put back, and all of it in the history in words: parts turned on and off and children by name too, and nobody's own.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task What_was_changed_is_told_and_can_be_put_back(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Changed by alex on", await PostAsync(alex, "/settings/value", ("id", "alpha.seats"), ("value", "6")));
        Assert.Contains("Past changes", await PostAsync(alex, "/settings/reset", ("id", "alpha.seats")));
        async Task<JsonElement> SeatsAsync() => (await parent.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "alpha.seats");
        var seats = await SeatsAsync();
        Assert.Equal(("4", "SETTING_SOURCE_USUAL", false), (seats.GetProperty("value").GetString(), seats.GetProperty("source").GetString(), seats.TryGetProperty("chosen", out _)));
        Assert.True(seats.GetProperty("yoursToChange").GetBoolean());
        // Somebody chose something newer than the page showed: it stays, and the page says so.
        (await parent.PutAsJsonAsync("/v1/settings/alpha.style", new { value = "curry" }, Ct)).EnsureSuccessStatusCode();
        Assert.Contains("wasn't put back", WebUtility.HtmlDecode(await PostAsync(alex, "/settings/reset", ("id", "alpha.style"), ("seen", "roast"))));
        Assert.Contains("name=\"seen\" value=\"curry\"", await alex.GetStringAsync("/settings/apps/alpha", Ct));
        // Again, and there's nothing to put back.
        (await parent.PostAsJsonAsync("/v1/settings/alpha.seats:reset", new { }, Ct)).EnsureSuccessStatusCode();
        await PostAsync(alex, "/settings/value", ("id", Rota), ("subject", "1"), ("value", "false"));
        (await parent.PutAsJsonAsync("/v1/parts/chores", new { on = false }, Ct)).EnsureSuccessStatusCode();
        (await parent.PutAsJsonAsync("/v1/parts/chores", new { on = true, adultsOnly = true }, Ct)).EnsureSuccessStatusCode();
        (await parent.PutAsJsonAsync("/v1/parts/chores", new { on = true }, Ct)).EnsureSuccessStatusCode();
        (await child.PutAsJsonAsync("/v1/people/me/settings/home.week_starts", new { value = "Sunday" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();

        async Task<List<string>> ToldAsync(string id = "") =>
            [.. (await parent.GetFromJsonAsync<JsonElement>("/v1/setting-changes?id=" + id, Ct)).GetProperty("changes").EnumerateArray().Select(c => string.Join('|', new[] { "title", "subject", "was", "became" }.Select(f => c.TryGetProperty(f, out var v) ? v.GetString() : "")))];
        Assert.Equal(["Chores||off, for everyone|on, for adults", "Chores||on, for everyone|off, for everyone", "Rota|Robin||off", "Cooking|||Curries", "Seats||6|", "Seats|||6"], await ToldAsync());
        Assert.Equal(2, (await ToldAsync("alpha.seats")).Count);
        Assert.Empty(await ToldAsync("home.week_starts"));
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync("/v1/setting-changes", Ct)).StatusCode);
        var page = WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/changes", Ct));
        Assert.Contains("From usual to 6, by alex", page);
        Assert.Contains("Rota, for Robin", page);
        // Only what's not as usual is left in "Changed".
        var changed = await alex.GetStringAsync("/settings?show=changed", Ct);
        Assert.Contains("/settings/apps/chores?at=chores.rota#chores.rota", changed);
        Assert.Contains("Robin: off", changed);
        // A part opened to fewer is changed too, and search finds what isn't a setting.
        Assert.Contains("part-chores", changed);
        Assert.DoesNotContain("part-alpha", changed);
        foreach (var (q, found) in new[] { ("alpha", "part-alpha"), ("weather", "/weather/place"), ("time zone", "/time-zone\""), ("phones", "/notifications\"") }) Assert.Contains(found, MainOf(await alex.GetStringAsync("/settings?q=" + q, Ct)));
        Assert.Contains("Nothing here has", await alex.GetStringAsync("/settings?q=zebra", Ct));
        Assert.DoesNotContain("alpha.seats", changed);
    }

    /// <summary>A child has the page, with what's theirs to choose and nothing of the home's.</summary>
    [Fact]
    public async Task A_child_sees_only_what_they_may_set()
    {
        await using var foyer = await StartAsync(split: false);
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Equal(HttpStatusCode.Redirect, (await robin.GetAsync("/settings/apps/chores", Ct)).StatusCode);
        var page = await robin.GetStringAsync("/settings", Ct);
        Assert.Contains("yours-home.week_starts-value", page);
        foreach (var no in new[] { "/settings/value", "/settings/part", "alpha.seats", "/settings/changes", "<h2>Parts" }) Assert.DoesNotContain(no, page);
        Assert.Contains("You: Sunday.", await PostAsync(robin, "/settings/yours", ("id", "home.week_starts"), ("value", "Sunday")));
        Assert.Contains("As at home: Monday.", await PostAsync(robin, "/settings/yours/reset", ("id", "home.week_starts")));
        await PostAsync(robin, "/settings/value", ("id", "home.week_starts"), ("value", "Sunday"));
        Assert.Equal("Monday", Reader(foyer, "alpha").Work(Of(foyer, "home.week_starts"), Whom.Home).Value);
    }

    /// <summary>However it's asked for: the one place that writes looks at whose it is to say.</summary>
    [Fact]
    public async Task Nobody_changes_what_isnt_theirs()
    {
        await using var foyer = await StartAsync(split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var gran = await foyer.SignInAsync("gran");
        using var robin = await foyer.SignInAsync("child-robin");
        var (me, hers, childs) = (await IdAsync(foyer, "alex"), await IdAsync(foyer, "gran"), await IdAsync(foyer, "child-robin"));
        Asker adult = new(Standing.Adult, false, false, new HashSet<string>(), me), child = new(Standing.Child, false, false, new HashSet<string>(), childs), assistant = new(Standing.Adult, true, true, new HashSet<string>(), me);
        Task Set(Asker who, From at, Guid? person = null) => Writer(foyer).WriteAsync([SettingChange.Value("home.time_zone", at, "Australia/Perth", person)], who, Ct);
        foreach (var no in new Func<Task>[] { () => Set(child, From.Household), () => Set(assistant, From.Household), () => Set(assistant, From.Person, me), () => Set(adult, From.Person, hers), () => Set(child, From.Person, me) })
        {
            await Assert.ThrowsAsync<SettingNotTheirsException>(no);
        }

        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes"));
        await Set(child, From.Person, childs);
        await Writer(foyer).WriteAsync([SettingChange.Value("home.time_zone", From.Person, "Asia/Tokyo", childs)], adult, Ct); // a child's, by an adult
        await Set(adult, From.Household);
    }

    /// <summary>Each setting there is, at each level it has, seen in another container by whoever it's for and nobody else; then a lock over it, and gone again. Writers take turns.</summary>
    [Fact]
    public async Task Each_level_is_seen_in_every_container_by_whom_its_for()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        var me = await IdAsync(foyer, "alex");
        var far = Reader(foyer, "chores");
        var all = foyer.Front.Services.GetRequiredService<ModuleSet>().Settings.Select(s => s.Setting).ToList();
        foreach (var (at, whom, other) in new[] { (From.Platform, Whom.Platform, (Whom?)null), (From.Household, Whom.Home, Whom.Platform), (From.Subject, Whom.For("1"), Whom.For("2")), (From.Person, Whom.Person("alex"), Whom.Person("child-robin")) })
        {
            var some = all.Where(s => SettingRules.Holds(s, at)).ToList();
            SettingChange To(Setting s, string? value) => SettingChange.Value(s.Id, at, value, at == From.Person ? me : null, at == From.Subject ? "1" : "");
            // All at once, each on its own.
            await Task.WhenAll(some.Select(s => Writer(foyer).WriteAsync([To(s, Another(s))], Adult(me), Ct)));
            await UntilAsync(() => some.All(s => far.Work(s, whom).Value == Another(s)));
            if (other is { } someone) Assert.All(some, s => Assert.Equal(far.Work(s, Whom.Platform).Value, far.Work(s, someone).Value));
            if (at > From.Platform)
            {
                await Writer(foyer).WriteAsync([.. some.Select(s => new SettingChange(s.Id, From.Platform, said => said with { Locked = true }))], Adult(me), Ct);
                await UntilAsync(() => some.All(s => far.Work(s, whom).Locked == From.Platform));
                Assert.All(some.Where(s => !s.Narrowing), s => Assert.NotEqual(at, far.Work(s, whom).Of));
                foreach (var s in some.Where(s => !s.Narrowing)) await Assert.ThrowsAsync<SettingRefusedException>(() => Writer(foyer).WriteAsync([To(s, Another(s) == s.Usual ? "true" : s.Usual)], Adult(me), Ct));
                await Writer(foyer).WriteAsync([.. some.Select(s => new SettingChange(s.Id, From.Platform, said => said with { Locked = false }))], Adult(me), Ct);
                await UntilAsync(() => some.All(s => far.Work(s, whom).Value == Another(s)));
            }

            await Writer(foyer).WriteAsync([.. some.Select(s => To(s, null))], Adult(me), Ct);
            await UntilAsync(() => some.All(s => far.Work(s, whom).Of < at));
        }

        // The history has each of them, and none that changed nothing.
        var count = await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes");
        await Writer(foyer).WriteAsync([SettingChange.Value("alpha.seats", From.Household, null)], Adult(me), Ct);
        Assert.Equal(count, await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes"));
        Assert.Equal("none 5, 5 none", await AskAsync(foyer, "SELECT string_agg(coalesce(value_before, 'none') || ' ' || coalesce(value, 'none'), ', ' ORDER BY id) FROM home.setting_changes WHERE setting = 'alpha.seats' AND level = 4"));
    }

    /// <summary>One that isn't what's usual, and for one that narrows, "off": "on" is only what's above it.</summary>
    private static string Another(Setting s) => s.Kind switch
    {
        SettingKind.Flag => s.Narrowing || s.Usual == "true" ? "false" : "true",
        SettingKind.Choice or SettingKind.Weekday => s.Choices!.Select(c => c.Value).First(v => v != s.Usual),
        SettingKind.TimeZone => "Australia/Perth",
        SettingKind.TimeOfDay => s.Usual == "18:30" ? "18:45" : "18:30",
        SettingKind.Text => "Something else",
        SettingKind.Order => string.Join(',', s.Usual.Split(',').Reverse()),
        _ => (int.Parse(s.Usual, CultureInfo.InvariantCulture) is var n && n < s.Most ? n + 1 : n - 1).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>All or none, and one refused leaves no trace.</summary>
    [Fact]
    public async Task One_that_cant_be_kept_takes_the_others_with_it()
    {
        await using var foyer = await StartAsync(split: false);
        await Assert.ThrowsAsync<SettingRefusedException>(() => Writer(foyer).WriteAsync([SettingChange.Value("alpha.seats", From.Household, "6"), SettingChange.Value("alpha.style", From.Household, "stew")], Adult(null), Ct));
        await Assert.ThrowsAsync<SettingRefusedException>(() => Writer(foyer).WriteAsync([SettingChange.Value("alpha.nothing", From.Household, "6")], Adult(null), Ct));
        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes"));
        Assert.Equal("4", Reader(foyer, "alpha").Work(Of(foyer, "alpha.seats"), Whom.Home).Value);
    }

    /// <summary>Named in the server's own Foyer:Fixed, no page changes it, and the page is told why.</summary>
    [Fact]
    public async Task What_the_server_fixes_stays()
    {
        await using var foyer = await StartAsync(split: true, "--Alpha:Seats=8", "--Foyer:Fixed=alpha.seats, chores.rota");
        using var parent = await foyer.ApiAsync("parent");
        await parent.GetAsync("/v1/people/me/access", Ct);
        using var no = await parent.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "6" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, no.StatusCode);
        Assert.Contains("whoever runs Foyer", await no.Content.ReadAsStringAsync(Ct));
        // Chosen before it was fixed: kept, and not what's in use, nor said to be.
        await KeptOddly.SetAsync(foyer.Database, "alpha.seats", "6");
        var seats = (await parent.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "alpha.seats");
        Assert.Equal("8", seats.GetProperty("value").GetString());
        // A feature that's fixed is on for those it wasn't turned off for, and can still be turned off for one.
        (await parent.PutAsJsonAsync("/v1/features/" + Rota, new { subject = "1", on = false }, Ct)).EnsureSuccessStatusCode();
        var far = Reader(foyer, "chores");
        await UntilAsync(() => far.Work(Of(foyer, Rota), Whom.For("1")).Value == "false");
        Assert.Equal("true", far.Work(Of(foyer, Rota), Whom.For("2")).Value);
        Assert.StartsWith("8 seats", await parent.GetStringAsync("/alpha/v1/table", Ct));
    }

    /// <summary>Everything at its least, at its most, and mixed: it starts, is ready, and Home answers.</summary>
    [Fact]
    public async Task Whatever_is_chosen_it_starts_and_home_answers()
    {
        await using var foyer = await StartAsync();
        using var alex = await foyer.SignInAsync("alex");
        var me = await IdAsync(foyer, "alex");
        var random = new Random(19);
        var all = foyer.Front.Services.GetRequiredService<ModuleSet>().Settings.Select(s => s.Setting).ToList();
        for (var round = 0; round < 5; round++)
        {
            string End(Setting s)
            {
                var most = round == 1 || round > 1 && random.Next(2) == 0;
                return s.Kind switch
                {
                    SettingKind.Flag => most ? "true" : "false",
                    SettingKind.Choice or SettingKind.Weekday => (most ? s.Choices![^1] : s.Choices![0]).Value,
                    SettingKind.TimeZone => most ? "Pacific/Kiritimati" : "Pacific/Pago_Pago",
                    SettingKind.TimeOfDay => most ? "23:59" : "00:00",
                    SettingKind.Text => most ? new('x', s.Most) : "",
                    SettingKind.Order => most ? string.Join(',', s.Usual.Split(',').Reverse()) : s.Usual,
                    _ => (most ? s.Most : s.Least).ToString(CultureInfo.InvariantCulture),
                };
            }

            await Writer(foyer).WriteAsync([.. all.Where(s => SettingRules.Holds(s, From.Household)).Select(s => SettingChange.Value(s.Id, From.Household, End(s))),
                .. all.Where(s => SettingRules.Holds(s, From.Person)).Select(s => SettingChange.Value(s.Id, From.Person, End(s), me))], Adult(me), Ct);
            await foyer.StopOneAsync("alpha");
            await foyer.StartOneAsync("alpha");
            foreach (var path in new[] { "/", "/settings", "/notifications", "/alpha/plan" }) Assert.Equal((path, HttpStatusCode.OK), (path, (await alex.GetAsync(path, Ct)).StatusCode));
        }
    }

    /// <summary>The page's own switches still go where they did, and one person's leave another's alone.</summary>
    [Fact]
    public async Task A_persons_notifications_and_time_zone_are_theirs()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        foreach (var http in new[] { parent, child }) await http.GetAsync("/v1/people/me/access", Ct);
        (await child.PostAsJsonAsync("/v1/notification-preferences", new { kinds = new[] { new { kind = "alpha.dinner", enabled = false } } }, Ct)).EnsureSuccessStatusCode();
        (await child.PatchAsJsonAsync("/v1/time-zone", new { chosen = "Australia/Perth" }, Ct)).EnsureSuccessStatusCode();
        static async Task<(bool, string)> HasAsync(HttpClient http) =>
        (
            (await http.GetFromJsonAsync<JsonElement>("/v1/notification-preferences", Ct)).GetProperty("kinds").EnumerateArray().Single(k => k.GetProperty("kind").GetString() == "alpha.dinner") is var kind && kind.TryGetProperty("enabled", out var on) && on.GetBoolean(),
            (await http.GetFromJsonAsync<JsonElement>("/v1/time-zone", Ct)).GetProperty("inUse").GetString()!
        );
        Assert.Equal((false, "Australia/Perth"), await HasAsync(child));
        Assert.Equal((true, "Australia/Brisbane"), await HasAsync(parent));
        // Back to the home's.
        (await child.PatchAsJsonAsync("/v1/time-zone", new { chosen = "" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((false, "Australia/Brisbane"), await HasAsync(child));
    }
}
