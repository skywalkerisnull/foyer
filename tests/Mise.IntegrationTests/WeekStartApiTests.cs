using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mise.Server.Plans;
using Npgsql;

namespace Mise.IntegrationTests;

/// <summary>A database of its own: every other test's weeks start on Saturday.</summary>
[CollectionDefinition(Name)]
public sealed class WeekStartCollection : ICollectionFixture<MiseFixture>
{
    public const string Name = "week-start";
}

/// <summary>Weeks starting on another day (ADR-0019, step 9), rehearsed over made-up plans with odd rows among them.</summary>
[Collection(WeekStartCollection.Name)]
public class WeekStartApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static int number;
    private static readonly string[] Tables = ["meal_entries", "shopping_checks", "shopped_weeks", "coles_sends"];

    /// <summary>By the household's clock, as Mise has it.</summary>
    private static readonly DateOnly Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")).DateTime);

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var db = new NpgsqlConnection(fixture.Database + ";Search Path=mise");
        await db.OpenAsync(Ct);
        return db;
    }

    private static async Task RunAsync(NpgsqlConnection db, string sql, params object[] values)
    {
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var value in values) command.Parameters.Add(new NpgsqlParameter { Value = value });
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Every row of every table a week is in, whole.</summary>
    private static async Task<string> AllAsync(NpgsqlConnection db)
    {
        var all = new List<string>();
        foreach (var table in Tables)
        {
            await using var command = new NpgsqlCommand($"SELECT coalesce(string_agg(t::text, E'\\n' ORDER BY t::text), '') FROM {table} t", db);
            all.Add(table + ":\n" + (string)(await command.ExecuteScalarAsync(Ct))!);
        }

        return string.Join("\n\n", all);
    }

    /// <summary>
    /// A year of dinners and two weeks to come, weeks starting on that day: begun lists and not, a meal moved after shopping, a dish, leftovers, ticks for a week with no meals,
    /// a list whose day is no week's first, and two of those two days apart.
    /// </summary>
    private static async Task MakeAsync(NpgsqlConnection db, DayOfWeek starts)
    {
        await RunAsync(db, "TRUNCATE meal_entries, shopping_checks, shopped_weeks, coles_sends, week_changes CASCADE");
        // Mise only heeds a number higher than the last it saw, so each home made up here has one.
        await RunAsync(db, "INSERT INTO week_changes VALUES ($1, $2, ($2 + 6) % 7, true, 'made up', now() - interval '1 year')", number += 1000, (short)starts);
        var first = Weeks.StartOf(Today, starts).AddDays(-364);
        await RunAsync(db, """
            INSERT INTO meal_entries (id, date, slot, status, kind, title, shopping_week, created_by, created_at, placed_at)
            SELECT gen_random_uuid(), $1::date + i, 4, CASE WHEN i % 13 = 0 THEN 2 ELSE 1 END, 5, 'Toast ' || i, $1::date + i / 7 * 7 - CASE WHEN i % 11 = 0 AND i > 7 THEN 7 ELSE 0 END, 'made up', now(), now() FROM generate_series(0, 384) i
            """, first);
        await RunAsync(db, """
            INSERT INTO meal_entries (id, date, slot, status, kind, title, shopping_week, created_by, created_at, placed_at, with_entry_id)
            SELECT gen_random_uuid(), date, slot, status, 5, 'Peas', shopping_week, 'made up', now(), now(), id FROM meal_entries WHERE status = 1 AND extract(day FROM date) = 9
            """);
        await RunAsync(db, "INSERT INTO shopping_checks (week_start, item_key, checked, checked_at) SELECT $1::date + w * 7, 'item ' || k, k % 2 = 0, now() - interval '1 hour' FROM generate_series(0, 60, 3) w, generate_series(1, 5) k", first);
        await RunAsync(db, "INSERT INTO shopped_weeks SELECT $1::date + w * 7, 1, 'made up', now() - interval '1 hour' FROM generate_series(0, 50, 4) w", first);
        await RunAsync(db, "INSERT INTO coles_sends SELECT $1::date + w * 7, s::text, 'Milk', s, 'made up', now() - interval '1 hour' FROM generate_series(1, 52, 3) w, generate_series(1, 3) s", first);
        await RunAsync(db, "INSERT INTO shopping_checks (week_start, item_key, checked, checked_at) SELECT $1::date + d, 'item 1', true, now() - interval '1 hour' FROM unnest(ARRAY[2, 4]) d", first);
    }

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<JsonNode> PreviewAsync(HttpClient http, DayOfWeek to) => await ReadAsync(await http.GetAsync($"/mise/v1/week-start/{to}", Ct));

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient http, JsonNode seen) => http.PostAsJsonAsync("/mise/v1/week-start",
        new { starts = (string)seen["starts"]!, number = (int?)seen["number"] ?? 0, begun = (seen["begun"]?.AsArray() ?? []).Select(b => (string)b!["weekStart"]!) }, Ct);

    /// <summary>Looks at what it would do, then does it.</summary>
    private static async Task<HttpResponseMessage> ChangeAsync(HttpClient http, DayOfWeek to) => await ChangeAsync(http, await PreviewAsync(http, to));

    [Fact]
    public async Task Whichever_day_it_was_and_becomes_putting_it_back_leaves_every_row_as_it_was()
    {
        using var parent = await fixture.ApiClientAsync("parent");
        await using var db = await OpenAsync();
        foreach (var from in Enum.GetValues<DayOfWeek>())
        {
            foreach (var to in Enum.GetValues<DayOfWeek>().Where(d => d != from))
            {
                await MakeAsync(db, from);
                var before = await AllAsync(db);
                await ReadAsync(await ChangeAsync(parent, to));
                var changed = await AllAsync(db);
                Assert.NotEqual(before, changed);
                Assert.Equal(before.Split('\n').Length, changed.Split('\n').Length);
                await ReadAsync(await ChangeAsync(parent, from));
                Assert.Equal(before, await AllAsync(db));
            }
        }
    }

    [Fact]
    public async Task A_begun_list_keeps_what_it_buys_and_nothing_is_done_by_halves()
    {
        using var parent = await fixture.ApiClientAsync("parent");
        await using var db = await OpenAsync();
        await MakeAsync(db, DayOfWeek.Saturday);
        var list = Weeks.StartOf(Today, DayOfWeek.Saturday);
        await RunAsync(db, "INSERT INTO coles_sends VALUES ($1, '99', 'Rice', 4, 'made up', now() - interval '1 hour') ON CONFLICT DO NOTHING", list);
        async Task<string[]> MealsAsync(DateOnly week) => [.. (await ReadAsync(await parent.GetAsync($"/mise/v1/weeks/{week:yyyy-MM-dd}/shopping-list", Ct)))["meals"]!.AsArray().Select(m => (string)m!["entry"]!["id"]!).Order()];
        var meals = await MealsAsync(list);
        Assert.NotEmpty(meals);

        var preview = await ReadAsync(await parent.GetAsync("/mise/v1/week-start/Monday", Ct));
        Assert.Equal("", (string?)preview["refused"] ?? "");
        var begun = preview["begun"]!.AsArray().Single(b => (string)b!["weekStart"]! == $"{list:yyyy-MM-dd}")!;
        Assert.Equal($"{list.AddDays(2):yyyy-MM-dd}", (string)begun["becomes"]!);
        Assert.True((int)begun["packsSent"]! >= 4);

        // Half-way, it fails.
        var before = await AllAsync(db);
        await RunAsync(db, "CREATE FUNCTION no() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'no'; END $$; CREATE TRIGGER no BEFORE INSERT ON week_changes FOR EACH ROW EXECUTE FUNCTION no()");
        Assert.False((await ChangeAsync(parent, preview)).IsSuccessStatusCode);
        await RunAsync(db, "DROP TRIGGER no ON week_changes; DROP FUNCTION no()");
        Assert.Equal(before, await AllAsync(db));

        // While somebody is writing a week, it waits and then says so.
        await using (var other = await OpenAsync())
        await using (var tx = await other.BeginTransactionAsync(Ct))
        {
            await RunAsync(other, "SELECT pg_advisory_xact_lock_shared(hashtextextended((SELECT replace(id::text, '-', '') FROM home.households) || $1, 0))", "/mise.week");
            var busy = await ChangeAsync(parent, preview);
            Assert.Equal(HttpStatusCode.BadRequest, busy.StatusCode);
            Assert.Contains("Try again in a moment", await busy.Content.ReadAsStringAsync(Ct));
        }

        // Nor while a meal it moves is being changed: a lock met further on says the same.
        await using (var other = await OpenAsync())
        await using (var tx = await other.BeginTransactionAsync(Ct))
        {
            await RunAsync(other, "SELECT FROM meal_entries WHERE title = 'Toast 370' FOR UPDATE");
            var busy = await ChangeAsync(parent, preview);
            Assert.Equal(HttpStatusCode.BadRequest, busy.StatusCode);
            Assert.Contains("Try again in a moment", await busy.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(before, await AllAsync(db));

        // Another list begun since the preview would keep its meals: looked at again first.
        await RunAsync(db, "INSERT INTO shopping_checks (week_start, item_key, checked, checked_at) VALUES ($1, 'since', true, now())", list.AddDays(70));
        Assert.Contains("A list has been begun since you looked", await (await ChangeAsync(parent, preview)).Content.ReadAsStringAsync(Ct));
        await RunAsync(db, "DELETE FROM shopping_checks WHERE item_key = 'since'");
        Assert.Equal(before, await AllAsync(db));

        await ReadAsync(await ChangeAsync(parent, preview));
        Assert.Contains("just changed", await (await ChangeAsync(parent, preview)).Content.ReadAsStringAsync(Ct));
        // Nothing was lost from it: a meal whose own week is now this one may have joined it.
        Assert.Empty(meals.Except(await MealsAsync(list.AddDays(2))));
        // Its day is still this week's or later, so the only other change is back.
        Assert.Contains("can only go back to Saturday", (string)(await ReadAsync(await parent.GetAsync("/mise/v1/week-start/Wednesday", Ct)))["refused"]!);

        // A form left open since before, by its middle day, and a meal added now.
        (await parent.PostAsJsonAsync($"/mise/v1/weeks/{list.AddDays(3):yyyy-MM-dd}/shopping-list:shopped", new { shopped = true }, Ct)).EnsureSuccessStatusCode();
        await using (var command = new NpgsqlCommand("SELECT week_start FROM shopping_starts ORDER BY number DESC LIMIT 1", db)) Assert.Equal(list.AddDays(2), (DateOnly)(await command.ExecuteScalarAsync(Ct))!);
        var sunday = list.AddDays(8);
        var added = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date = $"{sunday:yyyy-MM-dd}", slot = "MEAL_SLOT_LUNCH", kind = "MEAL_KIND_NOTE", note = "Soup" }, Ct));
        Assert.Equal($"{list.AddDays(2):yyyy-MM-dd}", (string)added["shoppingWeek"]!);
    }

    /// <summary>It was read to be moved, and somebody removes it before it is.</summary>
    [Fact]
    public async Task A_meal_removed_during_a_change_is_only_gone()
    {
        using var parent = await fixture.ApiClientAsync("parent");
        await using var db = await OpenAsync();
        await MakeAsync(db, DayOfWeek.Saturday);
        var preview = await PreviewAsync(parent, DayOfWeek.Monday);
        Task<HttpResponseMessage> change;
        await using (var other = await OpenAsync())
        await using (var tx = await other.BeginTransactionAsync(Ct))
        {
            await RunAsync(other, "DELETE FROM meal_entries WHERE title = 'Toast 370'");
            change = ChangeAsync(parent, preview);
            await using var waiting = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%FROM meal_entries%FOR NO KEY UPDATE%'", db);
            for (var i = 0; i < 80 && (long)(await waiting.ExecuteScalarAsync(Ct))! == 0; i++) await Task.Delay(50, Ct);
            Assert.False(change.IsCompleted);
            await tx.CommitAsync(Ct);
        }

        await ReadAsync(await change);
        await using var kept = new NpgsqlCommand("SELECT (SELECT count(*) FROM meal_entries) - (SELECT count(*) FROM week_change_meals)", db);
        Assert.Equal(0L, await kept.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Its_page_says_what_will_happen_then_does_it_and_settings_shows_it()
    {
        await using var db = await OpenAsync();
        await MakeAsync(db, DayOfWeek.Saturday);
        using var child = await fixture.ApiClientAsync("child");
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/mise/v1/week-start", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync("/mise/v1/week-start/Monday", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeAsync(child, new JsonObject { ["starts"] = "Monday" })).StatusCode);

        using var page = await fixture.PageClientAsync("robin");
        var html = await page.GetStringAsync("/mise/week?starts=Monday", Ct);
        Assert.Contains("Your week will be Monday to Sunday.", html);
        Assert.Contains("Change to Monday", html);
        var token = System.Text.RegularExpressions.Regex.Match(html, "id=\"week-change\".*?name=\"__RequestVerificationToken\" value=\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        var hidden = System.Text.RegularExpressions.Regex.Matches(html, "<input type=\"hidden\" name=\"(starts|number|begun)\" value=\"([^\"]+)\"").Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value));
        var posted = await page.PostAsync("/mise/week", new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. hidden]), Ct);
        Assert.Equal("/mise/week?done=true", posted.Headers.Location?.OriginalString);
        Assert.Contains("Your weeks start on Monday now.", await page.GetStringAsync("/mise/week?done=true", Ct));

        var monday = Weeks.StartOf(Today, DayOfWeek.Monday);
        Assert.Equal($"{monday:yyyy-MM-dd}", (string)JsonNode.Parse(await page.GetStringAsync("/mise/offline/data", Ct))!["always"]!.AsArray()[0]!.ToString().Split('/')[^1]);
        var settings = await ReadAsync(await (await fixture.ApiClientAsync("parent")).GetAsync("/v1/settings", Ct));
        var row = settings["settings"]!.AsArray().Single(s => (string)s!["id"]! == "mise.week_starts")!;
        Assert.Equal(("Monday", "Monday", "/mise/week"), ((string)row["value"]!, (string)row["chosen"]!, (string)row["ownPage"]!));
        // Never by a plain write.
        Assert.Equal(HttpStatusCode.BadRequest, (await (await fixture.ApiClientAsync("parent")).PutAsJsonAsync("/v1/settings/mise.week_starts", new { value = "Sunday" }, Ct)).StatusCode);
    }
}
