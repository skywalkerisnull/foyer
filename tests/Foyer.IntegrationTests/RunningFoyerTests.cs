using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>Running Foyer (ADR-0019, step 5): who may, what it does to the home's choices in every container, changes that go back unless they're kept, and starting without any of it.</summary>
public sealed class RunningFoyerTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string RunBy = "--Foyer:RunBy=alex,test-parent";

    /// <summary>Whoever runs Foyer's alone: one that's tried first, and one that waits for a restart.</summary>
    private static readonly Setting<int> Pace = Setting.Number("alpha.pace", "Alpha:Pace", "Pace", "How fast.", 100, 1, 1000) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Risky = true };
    private static readonly Setting<int> Ovens = Setting.Number("alpha.ovens", "Alpha:Ovens", "Ovens", "How many.", 1, 1, 9) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Takes = Takes.Restart };

    private static Alpha Part()
    {
        var alpha = new Alpha();
        return new Alpha { Info = alpha.Info with { Settings = [.. alpha.Info.Settings ?? [], Pace, Ovens] } };
    }

    private Task<Arrangement> StartAsync(bool split = true, params string[] extra) => Arrangement.StartAsync(services, split, ["alpha"], () => [Part()], null, [RunBy, .. extra]);

    private static string InForce(Arrangement foyer, string id, string part = "alpha")
    {
        var reader = foyer.Of(part).Services.GetRequiredService<SettingsReader>();
        return reader.Work(reader.Find(id)!, Whom.Home).Value;
    }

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

    private static Task<HttpResponseMessage> SayAsync(HttpClient who, string id, object says, object? seen = null) => who.PutAsJsonAsync<object>("/v1/running/settings/" + id, seen is null ? new { says } : new { says, seen }, Ct);

    private static async Task<JsonElement> OneAsync(HttpClient who, string id) =>
        (await who.GetFromJsonAsync<JsonElement>("/v1/running/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == id);

    private static async Task<string> PostAsync(HttpClient who, string to, params (string, string)[] fields)
    {
        var token = Regex.Match(await who.GetStringAsync("/running", Ct), "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        var answer = await who.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
        return WebUtility.HtmlDecode(answer.Headers.Location is { } there ? await who.GetStringAsync(there, Ct) : await answer.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Only_the_adults_the_files_name_and_no_assistant()
    {
        await using var foyer = await StartAsync(split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("Only in the server", await alex.GetStringAsync("/running", Ct));
        Assert.Contains("href=\"/running\"", await alex.GetStringAsync("/settings", Ct));
        Assert.DoesNotContain("href=\"/running\"", await sam.GetStringAsync("/settings", Ct));
        foreach (var other in new[] { sam, robin })
        {
            foreach (var page in new[] { "/running", "/running/changes" }) Assert.NotEqual(HttpStatusCode.OK, (await other.GetAsync(page, Ct)).StatusCode);
        }

        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        using var helper = await foyer.AssistantAsync("parent");
        Assert.Equal(HttpStatusCode.OK, (await parent.GetAsync("/v1/running/settings", Ct)).StatusCode);
        foreach (var other in new[] { child, helper })
        {
            foreach (var list in new[] { "settings", "changes" }) Assert.Contains((await other.GetAsync("/v1/running/" + list, Ct)).StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
            Assert.Contains((await SayAsync(other, "alpha.seats", new { most = 2 })).StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
        }

        Assert.Equal("4", InForce(foyer, "alpha.seats", "foyer"));
        // What's secret is only said to be there.
        var told = await parent.GetStringAsync("/v1/running/settings", Ct);
        Assert.DoesNotContain("Password", told);
        Assert.DoesNotContain("Host=", told);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task The_homes_choice_is_capped_and_fixed_and_comes_back(bool split)
    {
        await using var foyer = await StartAsync(split);
        var part = split ? "alpha" : "foyer";
        using var parent = await foyer.ApiAsync("parent");
        (await parent.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "9" }, Ct)).EnsureSuccessStatusCode();
        (await SayAsync(parent, "alpha.seats", new { most = 6 })).EnsureSuccessStatusCode();
        await UntilAsync(() => InForce(foyer, "alpha.seats", part) == "6");
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "8" }, Ct)).StatusCode);
        (await SayAsync(parent, "alpha.seats", new { value = "5", locked = true })).EnsureSuccessStatusCode();
        await UntilAsync(() => InForce(foyer, "alpha.seats", part) == "5");
        // A page from before that change is told so, and changes nothing.
        Assert.Equal(HttpStatusCode.BadRequest, (await SayAsync(parent, "alpha.seats", new { most = 12 }, seen: new { most = 6 })).StatusCode);
        // Nor can it be looser than what it is, or chosen for the home and left open.
        foreach (var bad in new object[] { new { most = 13 }, new { least = 5, most = 4 }, new { value = "7" }, new { value = "99", locked = true } }) Assert.Equal(HttpStatusCode.BadRequest, (await SayAsync(parent, "alpha.seats", bad)).StatusCode);
        Assert.Equal("5", InForce(foyer, "alpha.seats", part));
        (await SayAsync(parent, "alpha.seats", new { }, seen: new { value = "5", locked = true })).EnsureSuccessStatusCode();
        await UntilAsync(() => InForce(foyer, "alpha.seats", part) == "9");
        var changes = (await parent.GetFromJsonAsync<JsonElement>("/v1/running/changes?id=alpha.seats", Ct)).GetProperty("changes").EnumerateArray()
            .Select(c => string.Join('|', new[] { "was", "became" }.Select(f => c.TryGetProperty(f, out var v) ? v.GetString() : "")));
        Assert.Equal(["5, fixed|", "at most 6|5, fixed", "|at most 6"], changes);
    }

    [Fact]
    public async Task A_change_that_isnt_kept_goes_back()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        var answer = await SayAsync(parent, "alpha.pace", new { value = "2" });
        answer.EnsureSuccessStatusCode();
        // The change's own answer doesn't say what keeps it: that takes something that got through since.
        Assert.False((await answer.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("trial").GetProperty("id").GetString() is { Length: > 0 });
        // Changed again, it's still the first that it goes back to.
        (await SayAsync(parent, "alpha.pace", new { value = "3" })).EnsureSuccessStatusCode();
        await UntilAsync(() => InForce(foyer, "alpha.pace") == "3");
        Assert.Equal("100", (await OneAsync(parent, "alpha.pace")).GetProperty("trial").GetProperty("before").GetString());
        await AskAsync(foyer, "UPDATE home.setting_trials SET until = now()");
        await UntilAsync(() => InForce(foyer, "alpha.pace") == "100" && InForce(foyer, "alpha.pace", "foyer") == "100");
        Assert.False((await OneAsync(parent, "alpha.pace")).TryGetProperty("trial", out _));
        Assert.Equal(3L, await AskAsync(foyer, "SELECT count(*) FROM home.setting_changes WHERE setting = 'alpha.pace'"));
        Assert.Null(await AskAsync(foyer, "SELECT changed_by FROM home.setting_changes WHERE setting = 'alpha.pace' ORDER BY id DESC LIMIT 1"));
    }

    [Fact]
    public async Task Only_the_change_somebody_saw_working_is_kept()
    {
        await using var foyer = await StartAsync();
        using var parent = await foyer.ApiAsync("parent");
        Task<HttpResponseMessage> KeepAsync(string? trial) => parent.PostAsJsonAsync("/v1/running/settings/alpha.pace:keep", new { trial }, Ct);
        async Task<string?> TrialAsync() => (await OneAsync(parent, "alpha.pace")).GetProperty("trial").GetProperty("id").GetString();
        (await SayAsync(parent, "alpha.pace", new { value = "2" })).EnsureSuccessStatusCode();
        var first = await TrialAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await KeepAsync(first)).StatusCode);
        (await SayAsync(parent, "alpha.pace", new { value = "3" })).EnsureSuccessStatusCode();
        await AskAsync(foyer, "UPDATE home.setting_trials SET since = since - interval '1 minute'");
        Assert.Equal(HttpStatusCode.BadRequest, (await KeepAsync(first)).StatusCode);
        (await KeepAsync(await TrialAsync())).EnsureSuccessStatusCode();
        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.setting_trials"));
        await UntilAsync(() => InForce(foyer, "alpha.pace") == "3");
        // Containers were to look for changes less often until just now, so what's tried may not be everywhere yet: longer than usual.
        (await SayAsync(parent, "alpha.pace", new { value = "5" })).EnsureSuccessStatusCode();
        await AskAsync(foyer, "UPDATE home.setting_trials SET since = now() - interval '7 seconds'");
        (await SayAsync(parent, "home.settings_look", new { value = "3" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await KeepAsync(await TrialAsync())).StatusCode);
        await AskAsync(foyer, "UPDATE home.setting_trials SET since = now() - interval '14 seconds'");
        (await KeepAsync(await TrialAsync())).EnsureSuccessStatusCode();
        (await SayAsync(parent, "alpha.pace", new { value = "3" })).EnsureSuccessStatusCode();
        await AskAsync(foyer, "UPDATE home.setting_trials SET since = now() - interval '14 seconds'");
        (await KeepAsync(await TrialAsync())).EnsureSuccessStatusCode();
        // Put back to what it was, there's nothing left to try.
        (await SayAsync(parent, "alpha.pace", new { value = "4" })).EnsureSuccessStatusCode();
        (await SayAsync(parent, "alpha.pace", new { value = "3" })).EnsureSuccessStatusCode();
        Assert.Equal(0L, await AskAsync(foyer, "SELECT count(*) FROM home.setting_trials"));
    }

    /// <summary>One that shuts everyone out, and Foyer started again to be rid of it.</summary>
    [Fact]
    public async Task One_thats_over_is_gone_as_it_starts()
    {
        await using var foyer = await StartAsync(split: false);
        using var parent = await foyer.ApiAsync("parent");
        (await SayAsync(parent, "alpha.pace", new { value = "1" })).EnsureSuccessStatusCode();
        await foyer.StopOneAsync("foyer");
        await AskAsync(foyer, "UPDATE home.setting_trials SET until = now()");
        await foyer.StartOneAsync("foyer");
        Assert.Equal("100", InForce(foyer, "alpha.pace", "foyer"));
    }

    [Fact]
    public async Task One_that_waits_for_a_restart_says_both()
    {
        await using var foyer = await StartAsync(split: false);
        using var alex = await foyer.SignInAsync("alex");
        var page = await PostAsync(alex, "/running/say", ("id", "alpha.ovens"), ("value", "4"));
        Assert.Contains("Waiting for a restart", page);
        Assert.Contains("In use: 1. After a restart: 4.", page);
        await foyer.StopOneAsync("foyer");
        await foyer.StartOneAsync("foyer");
        Assert.Equal("4", InForce(foyer, "alpha.ovens", "foyer"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Started_without_whats_stored_it_uses_none_of_it_and_loses_none(bool split)
    {
        await using var before = await StartAsync(split);
        using (var parent = await before.ApiAsync("parent"))
        {
            (await parent.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "9" }, Ct)).EnsureSuccessStatusCode();
            (await SayAsync(parent, "alpha.ovens", new { value = "4" })).EnsureSuccessStatusCode();
            (await SayAsync(parent, "home.assistants", new { value = "true", locked = true })).EnsureSuccessStatusCode();
        }

        var rows = await AskAsync(before, "SELECT string_agg(v::text, ';' ORDER BY id) FROM home.setting_values v WHERE level IN (3, 4)");
        await using var foyer = await Arrangement.StartOnAsync(before.Database, services, split, ["alpha"], () => [Part()], null, RunBy, "--Foyer:Settings:Ignore=true");
        foreach (var part in split ? new[] { "foyer", "alpha" } : ["foyer"]) Assert.Equal(("4", "1"), (InForce(foyer, "alpha.seats", part), InForce(foyer, "alpha.ovens", part)));
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("child-robin");
        Assert.Contains("started without what", await alex.GetStringAsync("/", Ct));
        Assert.DoesNotContain("started without what", await robin.GetStringAsync("/", Ct));
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.BadRequest, (await SayAsync(api, "alpha.seats", new { most = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "2" }, Ct)).StatusCode);
        Assert.Equal(rows, await AskAsync(foyer, "SELECT string_agg(v::text, ';' ORDER BY id) FROM home.setting_values v WHERE level IN (3, 4)"));
        // Turning something off is all that can be done, for the home and for everyone, and what was stored beside it stays.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/v1/settings/alpha.specials", new { value = "true" }, Ct)).StatusCode);
        // Fixed on, too: that isn't in force meanwhile.
        (await api.PutAsJsonAsync("/v1/settings/home.assistants", new { value = "false" }, Ct)).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync("/v1/settings/alpha.specials", new { value = "false" }, Ct)).EnsureSuccessStatusCode();
        await UntilAsync(() => InForce(foyer, "home.assistants", "foyer") == "false");
        // Usually off already, it's said all the same, or it could be on again once what's stored counts.
        Assert.Equal("false", await AskAsync(foyer, "SELECT value FROM home.setting_values WHERE setting = 'alpha.specials' AND level = 4"));
        Assert.Equal(rows, await AskAsync(foyer, "SELECT string_agg(v::text, ';' ORDER BY id) FROM home.setting_values v WHERE level IN (3, 4) AND NOT (level = 4 AND setting IN ('home.assistants', 'alpha.specials'))"));
    }

    /// <summary>Turned off for one child meanwhile, she can't be put back until Foyer is started as usual, and then it's still off for her.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Turned_off_for_a_child_while_whats_stored_is_ignored_it_stays_off(bool split)
    {
        const string Rota = Foyer.Chores.ChoresPart.Rota;
        Task<Arrangement> OnAsync(string database, params string[] extra) => Arrangement.StartOnAsync(database, services, split, ["alpha", "chores"], () => [new Alpha(), new Foyer.Chores.ChoresPart()], null, [RunBy, .. extra]);
        var part = split ? "chores" : "foyer";
        static string For(Arrangement foyer, string part, string child)
        {
            var reader = foyer.Of(part).Services.GetRequiredService<SettingsReader>();
            return reader.Work(reader.Find(Rota)!, Whom.For(child)).Value;
        }

        string database;
        await using (var foyer = await OnAsync(await services.NewDatabaseAsync(), "--Foyer:Settings:Ignore=yes"))
        {
            database = foyer.Database;
            using var parent = await foyer.ApiAsync("parent");
            using var alex = await foyer.SignInAsync("alex");
            Task<HttpResponseMessage> RotaAsync(string child, string value) => parent.PutAsJsonAsync("/v1/settings/" + Rota, new { value, subject = child }, Ct);
            (await RotaAsync("1", "false")).EnsureSuccessStatusCode();
            await UntilAsync(() => For(foyer, part, "1") == "false");
            Assert.Equal(HttpStatusCode.BadRequest, (await RotaAsync("1", "true")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await parent.PostAsJsonAsync($"/v1/settings/{Rota}:reset", new { subject = "1" }, Ct)).StatusCode);
            // Only the child it's on for has a switch, and nobody has a way back.
            var page = await alex.GetStringAsync("/settings/apps/chores", Ct);
            Assert.DoesNotContain($"id=\"{Rota}-1-value\"", page);
            Assert.Contains($"id=\"{Rota}-2-value\"", page);
            Assert.DoesNotContain("formaction=\"/settings/reset\"", page);
        }

        await using var usual = await OnAsync(database);
        Assert.Equal(("false", "true"), (For(usual, part, "1"), For(usual, part, "2")));
        using var api = await usual.ApiAsync("parent");
        (await api.PostAsJsonAsync($"/v1/settings/{Rota}:reset", new { subject = "1" }, Ct)).EnsureSuccessStatusCode();
        await UntilAsync(() => For(usual, part, "1") == "true");
    }

    /// <summary>The version before honours a lock and passes over what it's fixed at, so what's fixed is kept where it doesn't look: the home's choice is what it finds.</summary>
    [Fact]
    public async Task Whats_fixed_isnt_half_read_by_the_version_before()
    {
        await using var foyer = await StartAsync(split: false);
        using var parent = await foyer.ApiAsync("parent");
        (await SayAsync(parent, "alpha.seats", new { value = "5", most = 8, locked = true })).EnsureSuccessStatusCode();
        Assert.Equal(("5", "f||8|5"), (InForce(foyer, "alpha.seats", "foyer"), await AskAsync(foyer, "SELECT concat_ws('|', locked, coalesce(value, ''), most, fixed_at) FROM home.setting_values WHERE setting = 'alpha.seats' AND level = 3")));
        // Read again from what's kept, as when it starts, it's fixed all the same.
        await foyer.StopOneAsync("foyer");
        await foyer.StartOneAsync("foyer");
        Assert.Equal("5", InForce(foyer, "alpha.seats", "foyer"));
        (await SayAsync(parent, "alpha.pace", new { value = "7" })).EnsureSuccessStatusCode();
        Assert.Equal("7|", await AskAsync(foyer, "SELECT concat(value, '|', fixed_at) FROM home.setting_values WHERE setting = 'alpha.pace' AND level = 3"));
    }

    /// <summary>The form as it's sent from a page that shows it.</summary>
    [Fact]
    public async Task A_limit_doesnt_make_the_homes_choice_everyones()
    {
        await using var foyer = await StartAsync(split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        (await parent.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "9" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("4", (await OneAsync(parent, "alpha.seats")).GetProperty("withoutHousehold").GetString());
        var refused = await PostAsync(alex, "/running/say", ("id", "alpha.seats"), ("value", "5"), ("least", "1"), ("most", "12"));
        Assert.Contains("Nothing was changed", refused);
        Assert.False((await OneAsync(parent, "alpha.seats")).TryGetProperty("says", out _));
        // Even where the limit is under what it usually is.
        foreach (var (most, seen) in new[] { ("8", "{}"), ("3", "{\"most\":8}") })
        {
            await PostAsync(alex, "/running/say", ("id", "alpha.seats"), ("seen", seen), ("value", "4"), ("least", "1"), ("most", most));
            Assert.Equal(most, InForce(foyer, "alpha.seats", "foyer"));
            Assert.False((await OneAsync(parent, "alpha.seats")).GetProperty("says").TryGetProperty("value", out _));
        }

        // Loosened again, the box still has the three the old limit made of it, and that isn't chosen for anyone.
        Assert.Equal("3", (await OneAsync(parent, "alpha.seats")).GetProperty("withoutHousehold").GetString());
        await PostAsync(alex, "/running/say", ("id", "alpha.seats"), ("seen", "{\"most\":3}"), ("value", "3"), ("least", "1"), ("most", "8"));
        Assert.Equal("8", InForce(foyer, "alpha.seats", "foyer"));
        Assert.False((await OneAsync(parent, "alpha.seats")).GetProperty("says").TryGetProperty("value", out _));
    }
}
