using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Chores;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>ADR-0012, as the household meets it: chosen in one place, and so wherever the part runs.</summary>
public sealed partial class FeaturesTests(Services services)
{
    private const string Rota = ChoresPart.Rota, Stars = ChoresPart.Stars, Page = "/chores/rota", Turns = "/chores/v1/turns";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => [false, true];

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    private Task<Arrangement> StartAsync(bool split) => Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart()], null);

    private static async Task<HttpStatusCode> SetAsync(HttpClient http, string feature, object change) => (await http.PutAsJsonAsync("/v1/features/" + feature, change, Ct)).StatusCode;

    private static async Task<JsonElement> ReadAsync(HttpClient http, string id) =>
        (await http.GetFromJsonAsync<JsonElement>("/v1/features", Ct)).GetProperty("features").EnumerateArray().Single(f => f.GetProperty("id").GetString() == id);

    private static bool Is(JsonElement of, string name) => of.TryGetProperty(name, out var value) && value.GetBoolean();

    private static async Task UntilAsync(HttpClient http, string path, string right)
    {
        var last = "";
        for (var i = 0; i < 40; i++)
        {
            if ((last = await http.GetStringAsync(path, Ct)) == right) return;
            await Task.Delay(150, Ct);
        }

        Assert.Fail($"{path} still says {last}");
    }

    /// <summary>As the settings page does, its form's token and all.</summary>
    private static async Task<string> TickAsync(HttpClient browser, string feature, bool on, string? child = null)
    {
        var fields = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", TokenField().Match(await browser.GetStringAsync("/settings/apps/chores", Ct)).Groups[1].Value), new("id", feature), new("value", "false") };
        if (on) fields.Add(new("value", "true"));
        if (child is not null) fields.Add(new("subject", child));
        var answer = await browser.PostAsync("/settings/value", new FormUrlEncodedContent(fields), Ct);
        return answer.Headers.Location?.ToString() ?? answer.StatusCode.ToString();
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_change_holds_wherever_the_part_runs_without_a_restart(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        var (all, robin, juno) = ("/chores/v1/on?feature=" + Rota, $"/chores/v1/on?feature={Rota}&child=1", $"/chores/v1/on?feature={Rota}&child=2");
        await UntilAsync(parent, robin, "true");

        Assert.Equal(HttpStatusCode.OK, await SetAsync(parent, Rota, new { subject = "1", on = false }));
        await UntilAsync(parent, robin, "false");
        Assert.Equal(("true", "true"), (await parent.GetStringAsync(all, Ct), await parent.GetStringAsync(juno, Ct)));

        // The household's off beats a child's on.
        await SetAsync(parent, Rota, new { subject = "2", on = true });
        await SetAsync(parent, Rota, new { on = false });
        await UntilAsync(parent, juno, "false");
        await UntilAsync(parent, all, "false");
        var off = await ReadAsync(parent, Rota);
        Assert.False(Is(off, "on"));
        Assert.True(Is(off, "usuallyOn"));
        Assert.All(off.GetProperty("subjects").EnumerateArray(), s => Assert.False(Is(s, "on")));

        // Left out, the household has what's usual again, and what was chosen for Robin alone still holds.
        await SetAsync(parent, Rota, new { });
        await UntilAsync(parent, juno, "true");
        Assert.Equal("false", await parent.GetStringAsync(robin, Ct));
        // And left out for Robin, he follows the household.
        await SetAsync(parent, Rota, new { subject = "1" });
        await UntilAsync(parent, robin, "true");
        Assert.False((await ReadAsync(parent, Rota)).GetProperty("subjects")[0].TryGetProperty("chosen", out _));
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using var kept = data.CreateCommand("SELECT (SELECT value IS NULL FROM home.settings WHERE id = 'chores.rota') AND (SELECT string_agg(subject || on_, ',') = '2true' FROM home.feature_choices)");
        Assert.Equal(true, await kept.ExecuteScalarAsync(Ct));
    }

    /// <summary>An older version is still running where the part is: nothing is claimed of a feature it hasn't said.</summary>
    [Fact]
    public async Task A_feature_its_part_hasnt_started_with_waits_for_it()
    {
        await using var foyer = await StartAsync(split: true);
        using var parent = await foyer.ApiAsync("parent");
        await KeptOddly.ForgetPartsWordAsync(foyer.Database, Rota);
        for (var i = 0; i < 40 && (await parent.GetStringAsync("/v1/features", Ct)).Contains(Rota, StringComparison.Ordinal); i++) await Task.Delay(150, Ct);
        Assert.DoesNotContain(Rota, await parent.GetStringAsync("/v1/features", Ct));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(parent, Rota, new { on = false }));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Only_an_adult_reads_or_changes_them_and_no_assistant(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var child = await foyer.ApiAsync("child");
        using var helper = await foyer.AssistantAsync("parent");
        using var parent = await foyer.ApiAsync("parent");
        foreach (var (who, refused) in new[] { (child, HttpStatusCode.Forbidden), (helper, HttpStatusCode.Unauthorized) })
        {
            Assert.Equal(refused, (await who.GetAsync("/v1/features", Ct)).StatusCode);
            Assert.Equal(refused, await SetAsync(who, Rota, new { on = false }));
            Assert.Equal(refused, await SetAsync(who, Rota, new { subject = "1", on = false }));
            // Nor are the children's names had from the part itself.
            Assert.Equal(refused, (await who.GetAsync("/chores/_parts/feature-subjects", Ct)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await foyer.NewBrowser().GetAsync("/chores/_parts/feature-subjects", Ct)).StatusCode);
        Assert.True(Is(await ReadAsync(parent, Rota), "on"));
        // Said, not guessed at.
        Assert.Equal(HttpStatusCode.NotFound, await SetAsync(parent, "chores.rotas", new { on = false }));
        Assert.Equal(HttpStatusCode.NotFound, await SetAsync(parent, "alpha.specials", new { on = true }));
        Assert.Equal(HttpStatusCode.NotFound, await SetAsync(parent, Rota, new { subject = "3", on = false }));
        Assert.Equal(HttpStatusCode.NotFound, await SetAsync(parent, Rota, new { subject = "", on = false }));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(parent, Stars, new { subject = "1", on = false }));
        // Each is among the settings too, and by either way it's the same one.
        (await parent.PutAsJsonAsync("/v1/settings/" + Rota, new { value = "false", subject = "1" }, Ct)).EnsureSuccessStatusCode();
        Assert.False(Is((await ReadAsync(parent, Rota)).GetProperty("subjects")[0], "on"));
        var listed = (await parent.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == Rota);
        Assert.Equal((true, "true", "child", "false"), (Is(listed, "feature"), listed.GetProperty("value").GetString(), listed.GetProperty("noun").GetString(), listed.GetProperty("subjects")[0].GetProperty("chosen").GetString()));
        foreach (var who in new[] { child, helper }) Assert.NotEqual(HttpStatusCode.OK, (await who.PutAsJsonAsync("/v1/settings/" + Rota, new { value = "true", subject = "1" }, Ct)).StatusCode);
    }

    private static async Task<(string[] Shown, JsonElement[] Hidden)> SettingsAsync(HttpClient http)
    {
        var all = await http.GetFromJsonAsync<JsonElement>("/v1/settings", Ct);
        return ([.. all.GetProperty("settings").EnumerateArray().Select(s => s.GetProperty("id").GetString()!)], all.TryGetProperty("hidden", out var hidden) ? [.. hidden.EnumerateArray()] : []);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_setting_is_away_with_its_feature_and_comes_back_as_it_was(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), ChoresPart.Asking()], null);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        const string Most = "/v1/settings/chores.most";
        (await parent.PutAsJsonAsync(Most, new { value = "5" }, Ct)).EnsureSuccessStatusCode();

        await SetAsync(parent, Rota, new { on = false });
        await Arrangement.SettleAsync();
        var (shown, hidden) = await SettingsAsync(parent);
        Assert.DoesNotContain("chores.most", shown);
        Assert.Contains(hidden, h => h.GetProperty("title").GetString() == "Rota");
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PutAsJsonAsync(Most, new { value = "6" }, Ct)).StatusCode);
        var page = await alex.GetStringAsync("/settings/apps/chores", Ct);
        Assert.DoesNotContain("chores.most-value", page);
        Assert.Contains("href=\"/settings/at/chores.rota\"", page);

        await SetAsync(parent, Rota, new { on = true });
        await Arrangement.SettleAsync();
        var back = (await parent.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "chores.most");
        Assert.Equal("5", back.GetProperty("value").GetString());

        // Off for Robin alone, it's the home's and Juno's still.
        await SetAsync(parent, Rota, new { subject = "1", on = false });
        await Arrangement.SettleAsync();
        (shown, hidden) = await SettingsAsync(parent);
        Assert.Contains("chores.most", shown);
        Assert.Contains(hidden, h => h.TryGetProperty("subject", out var whom) && whom.GetString() == "Robin");
        Assert.Equal(HttpStatusCode.BadRequest, (await parent.PutAsJsonAsync(Most, new { value = "6", subject = "1" }, Ct)).StatusCode);
        (await parent.PutAsJsonAsync(Most, new { value = "6", subject = "2" }, Ct)).EnsureSuccessStatusCode();
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_says_what_a_change_would_do_before_its_made(bool split)
    {
        static async Task<WhatChanges?> SaysAsync(ChangeAsked c, CancellationToken ct)
        {
            if (c.Value == "9") await Task.Delay(Timeout.Infinite, ct);
            return c.Setting == Stars ? new("Nobody has any stars yet.") : c.Value == "8" ? new($"No day off for {c.Subject ?? "anyone"}.", "/chores/rota", "Change the rota") : null;
        }

        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), ChoresPart.Asking(SaysAsync)], null);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        const string Effect = "/v1/settings/chores.most/effect?value=";
        async Task<string?> SaidAsync(string path) => (await parent.GetFromJsonAsync<JsonElement>(path, Ct)).TryGetProperty("says", out var says) ? says.GetString() : "";
        Assert.Equal("No day off for anyone.", await SaidAsync(Effect + "8"));
        Assert.Equal("No day off for 2.", await SaidAsync(Effect + "8&subject=2"));
        Assert.Equal("", await SaidAsync(Effect + "4"));
        Assert.Equal("Nobody has any stars yet.", await SaidAsync($"/v1/features/{Stars}/effect?on=true"));
        // It's off already.
        Assert.Equal("", await SaidAsync($"/v1/features/{Stars}/effect?on=false"));
        Assert.Equal("", await SaidAsync(Effect + "3&subject=1"));
        using var child = await foyer.ApiAsync("child-robin");
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync(Effect + "8", Ct)).StatusCode);

        async Task<string> SendAsync(params (string, string)[] fields) => (await ConnectionTests.PostAsync(alex, "/settings/value", [("id", "chores.most"), .. fields])).Headers.Location!.ToString();
        async Task<string?> ValueAsync() => (await parent.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "chores.most").GetProperty("value").GetString();

        // Nothing to say, nothing asked.
        Assert.DoesNotContain("/settings/deletes", await SendAsync(("value", "4")));
        Assert.Equal("4", await ValueAsync());
        var asks = await SendAsync(("value", "8"));
        Assert.Equal("/settings/deletes?id=chores.most&value=8", asks);
        Assert.Equal("4", await ValueAsync());
        var page = await alex.GetStringAsync(asks, Ct);
        Assert.Contains("No day off for anyone.", page);
        Assert.Contains("href=\"/chores/rota\"", page);
        Assert.DoesNotContain("/settings/deletes", await SendAsync(("value", "8"), ("told", "No day off for anyone.")));
        Assert.Equal("8", await ValueAsync());

        // No answer in time: said so, and theirs to go on with.
        asks = await SendAsync(("value", "9"));
        Assert.Contains("check what this changes", await alex.GetStringAsync(asks, Ct));
        Assert.DoesNotContain("/settings/deletes", await SendAsync(("value", "9"), ("told", "")));
        Assert.Equal("9", await ValueAsync());

        // Turned off, the part isn't asked, and there's no doubt to tell anyone of.
        (await parent.PutAsJsonAsync("/v1/parts/chores", new { on = false }, Ct)).EnsureSuccessStatusCode();
        var off = await parent.GetFromJsonAsync<JsonElement>(Effect + "8", Ct);
        Assert.False(Is(off, "unchecked"));
        Assert.False(off.TryGetProperty("says", out var still) && still.GetString() is { Length: > 0 });
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Off_its_tab_pages_and_api_are_gone_and_nothing_else(bool split)
    {
        await using var foyer = await StartAsync(split);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        Assert.Contains("href=\"/chores/rota\"", await alex.GetStringAsync("/chores/jobs", Ct));
        Assert.Contains("Whose turn", await alex.GetStringAsync(Page, Ct));
        Assert.Equal(HttpStatusCode.OK, (await parent.PostAsJsonAsync(Turns, new { text = "Juno: bins" }, Ct)).StatusCode);

        await SetAsync(parent, Rota, new { on = false });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "false");
        Assert.DoesNotContain("href=\"/chores/rota\"", await alex.GetStringAsync("/chores/jobs", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync(Page, Ct)).StatusCode);
        foreach (var answer in new[] { await parent.GetAsync(Turns, Ct), await parent.PostAsJsonAsync(Turns, new { text = "Juno: hall" }, Ct), await child.GetAsync(Turns, Ct), await parent.GetAsync("/chores/v1/stars", Ct) })
        {
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            var said = await answer.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(9, said.GetProperty("code").GetInt32()); // FAILED_PRECONDITION
            Assert.Matches("^(Rota|Stars) is turned off in Foyer's settings.$", said.GetProperty("message").GetString());
        }

        // Signed out, closed or not permitted come first, and say nothing of it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await new HttpClient { BaseAddress = foyer.Address }.GetAsync(Turns, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await foyer.NewBrowser().GetAsync(Page, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync(Turns, new { text = "Mine" }, Ct)).StatusCode);
        await parent.PutAsJsonAsync("/v1/parts/chores", new { on = true, adultsOnly = true }, Ct);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync(Turns, Ct)).StatusCode);

        // On again, all of it is there, but for what was refused.
        await SetAsync(parent, Rota, new { on = true });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "true");
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync(Page, Ct)).StatusCode);
        Assert.Equal("""{"turns":["Robin: dishes","Juno: bins"]}""", Regex.Replace(await parent.GetStringAsync(Turns, Ct), @"\s*([\[\]{}:,""])\s*(?=[\[\]{}""])|^\s+|\s+$", "$1"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Off_it_says_nothing_on_a_phone_or_the_calendar(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        await parent.PostAsJsonAsync("/v1/push-devices", new { endpoint = "https://fcm.googleapis.com/fcm/send/one", p256dh = Convert.ToBase64String([4, .. new byte[64]]).TrimEnd('=').Replace('+', '-').Replace('/', '_'), auth = Convert.ToBase64String(new byte[16]).TrimEnd('=') }, Ct);
        async Task<(int Listeners, bool Sent, bool Listed, string Days)> NowAsync(string about)
        {
            await using var scope = foyer.Of("chores").Services.CreateAsyncScope();
            var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
            return ((await notifier.ListenersAsync("chores", ChoresPart.Turn, Ct)).Count, await notifier.SendOnceAsync("chores", ChoresPart.Turn, "test-parent", about, DateTimeOffset.UtcNow, new("Your turn", "", Page, about), Ct),
                (await parent.GetStringAsync("/v1/notification-preferences", Ct)).Contains("chores.turn"), await parent.GetStringAsync("/v1/calendar?first_day=2026-12-28&last_day=2026-12-28", Ct));
        }

        var on = await NowAsync("one");
        Assert.Equal((1, true, true), (on.Listeners, on.Sent, on.Listed));
        Assert.Contains("Robin's turn", Regex.Unescape(on.Days));
        await SetAsync(parent, Rota, new { on = false });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "false");
        var off = await NowAsync("two");
        Assert.Equal((0, false, false), (off.Listeners, off.Sent, off.Listed));
        Assert.DoesNotContain("turn", off.Days);
        Assert.Contains("Bin night", off.Days);
        Assert.Single(foyer.Pushes.Sent);
    }

    /// <summary>Two adults with the page open: neither undoes the other's, as each switch sends only itself.</summary>
    [Fact]
    public async Task Two_adults_changing_at_once_both_hold()
    {
        await using var foyer = await StartAsync(split: false);
        var (alex, sam) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"));
        using var parent = await foyer.ApiAsync("parent");
        // Each has their page open, and with it the cookie their forms are for.
        foreach (var browser in new[] { alex, sam }) await browser.GetStringAsync("/settings/apps/chores", Ct);
        for (var round = 0; round < 5; round++)
        {
            var on = round % 2 == 1;
            var said = await Task.WhenAll(TickAsync(alex, Rota, on, "1"), TickAsync(sam, Rota, !on, "2"), TickAsync(sam, Stars, on), TickAsync(alex, Rota, true));
            Assert.All(said, to => Assert.StartsWith("/settings/apps/chores?saved=chores.", to));
            var rota = await ReadAsync(parent, Rota);
            Assert.Equal((true, on, !on, on), (Is(rota, "on"), Is(rota.GetProperty("subjects")[0], "on"), Is(rota.GetProperty("subjects")[1], "on"), Is(await ReadAsync(parent, Stars), "on")));
        }

        // The same one at the same moment: one of the two answers stands, and neither is an error.
        Assert.All(await Task.WhenAll(TickAsync(alex, Rota, true, "1"), TickAsync(sam, Rota, false, "1"), TickAsync(alex, Stars, true), TickAsync(sam, Stars, false)), to => Assert.StartsWith("/settings/apps/chores?saved=chores.", to));
        var last = (await ReadAsync(parent, Rota)).GetProperty("subjects")[0];
        Assert.Equal(Is(last, "on") ? "alex" : "sam", last.GetProperty("changedBy").GetString());
        Assert.Contains("Off. Changed by sam", await AfterAsync(TickAsync(sam, Rota, false, "1"), () => alex.GetStringAsync("/settings/apps/chores", Ct)));

        static async Task<T> AfterAsync<T>(Task first, Func<Task<T>> then)
        {
            await first;
            return await then();
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Names_are_only_for_someone_the_part_is_open_to(bool split)
    {
        await using var foyer = await StartAsync(split);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        await SetAsync(parent, Rota, new { subject = "1", on = false });
        Assert.Contains("Rota for Robin", await alex.GetStringAsync("/settings/apps/chores", Ct));

        // Closed to this adult alone.
        await alex.PostAsync("/people/access", new FormUrlEncodedContent([new("__RequestVerificationToken", TokenField().Match(await alex.GetStringAsync("/settings/apps/chores", Ct)).Groups[1].Value), new("id", "me"), new("shown", "chores"), new("was", "chores")]), Ct);
        await Arrangement.SettleAsync();
        var page = await alex.GetStringAsync("/settings/apps/chores", Ct);
        Assert.DoesNotContain("Robin", page);
        Assert.Contains("while Chores is running and open to you", page);
        // The household's own is still theirs to change; a child's isn't, whether or not there is one.
        Assert.Equal($"/settings/apps/chores?saved={Rota}#{Rota}", await TickAsync(alex, Rota, true));
        var (there, not) = (await TickAsync(alex, Rota, true, "1"), await TickAsync(alex, Rota, true, "9"));
        Assert.Contains("isn%27t%20open%20to%20you", there);
        // But for the row they named themselves.
        Assert.Equal(there, not.Replace($"{Rota}-9", $"{Rota}-1", StringComparison.Ordinal));
        var subjects = (await ReadAsync(parent, Rota)).GetProperty("subjects");
        Assert.Equal(("Robin", false), (subjects[0].GetProperty("name").GetString(), Is(subjects[0], "on")));
    }

    /// <summary>One that opens only to those let in: whoever isn't can't tell its features from ones there aren't.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_a_closed_part_can_do_is_only_for_an_adult_whos_in(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new ChoresPart { Info = new ChoresPart().Info with { StartsClosed = true } }], null, "--Home:FirstIn=alex");
        using var outside = await foyer.ApiAsync("parent");
        using var gran = await foyer.SignInAsync("gran");
        using var alex = await foyer.SignInAsync("alex");
        var me = (await outside.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().First(p => p.GetProperty("name").GetString() == "alex").GetProperty("id").GetString()!;
        await alex.PostAsync("/people/access", new FormUrlEncodedContent([new("__RequestVerificationToken", TokenField().Match(await alex.GetStringAsync("/people/" + me, Ct)).Groups[1].Value), new("id", me), new("shown", "chores"), new("on", "chores")]), Ct);
        await Arrangement.SettleAsync();

        foreach (var path in new[] { "/v1/features", "/v1/features?part=chores", "/v1/settings" }) Assert.DoesNotContain("chores", await outside.GetStringAsync(path, Ct));
        Assert.DoesNotContain("What's used in", WebUtility.HtmlDecode(await gran.GetStringAsync("/settings/apps/chores", Ct)));
        async Task<string> AnswerAsync(string feature, object change)
        {
            using var answer = await outside.PutAsJsonAsync("/v1/features/" + feature, change, Ct);
            Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
            return await answer.Content.ReadAsStringAsync(Ct);
        }

        var none = await AnswerAsync("chores.nothing", new { on = false });
        foreach (var change in new object[] { new { on = false }, new { subject = "1", on = false }, new { subject = "9", on = false }, new { } }) Assert.Equal(none, await AnswerAsync(Rota, change));
        // But for what they named themselves, it's one answer, and so is what a link to it comes to.
        Assert.Equal((await TickAsync(gran, "chores.nothing", false)).Replace("chores.nothing", Rota, StringComparison.Ordinal), await TickAsync(gran, Rota, false));
        async Task<string?> SentAsync(string id) => (await gran.GetAsync("/settings/at/" + id, Ct)).Headers.Location?.ToString();
        Assert.Equal((await SentAsync("chores.nothing"))?.Replace("chores.nothing", Rota, StringComparison.Ordinal), await SentAsync(Rota));
        foreach (var id in new[] { "chores.nothing", Rota }) Assert.Contains("That setting isn’t here any more.", WebUtility.HtmlDecode(await gran.GetStringAsync("/settings/apps/chores?at=" + id, Ct)));

        // Nothing was changed by any of it, and whoever's in has them all.
        Assert.Contains("What's used in Chores", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps/chores", Ct)));
        Assert.Contains("Rota for Robin", await alex.GetStringAsync("/settings/apps/chores", Ct));
        // By its page, as a browser's sign-in opens no API and whoever has a token here isn't in.
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync(Page, Ct)).StatusCode);
        Assert.Equal($"/settings/apps/chores?saved={Rota}#{Rota}", await TickAsync(alex, Rota, false));
        // The part's own container asks what's new every two seconds.
        for (var i = 0; i < 40 && (await alex.GetAsync(Page, Ct)).StatusCode != HttpStatusCode.NotFound; i++) await Task.Delay(150, Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync(Page, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/chores/jobs", Ct)).StatusCode);
    }

    /// <summary>Nor does the order of the parts, or its history, name one that's closed to them. What they choose leaves it where it was.</summary>
    [Fact]
    [Setting("home.parts_order")]
    public async Task The_order_of_parts_names_none_thats_closed()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, ["alpha", "beta", "chores"], () => [new Alpha(), new Beta(), new ChoresPart { Info = new ChoresPart().Info with { StartsClosed = true } }], null, "--Home:FirstIn=alex");
        using var outside = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        var me = (await outside.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().First(p => p.GetProperty("name").GetString() == "alex").GetProperty("id").GetString()!;
        await alex.PostAsync("/people/access", new FormUrlEncodedContent([new("__RequestVerificationToken", TokenField().Match(await alex.GetStringAsync("/people/" + me, Ct)).Groups[1].Value), new("id", me), new("shown", "chores"), new("on", "chores")]), Ct);
        await Arrangement.SettleAsync();
        const string order = "home.parts_order";
        var house = foyer.Front.Services.GetRequiredService<Foyer.Host.Home.HouseholdSettings>();
        await house.WriteAsync([Foyer.Host.Home.SettingChange.Value(order, Foyer.Host.Home.From.Household, "chores,beta,alpha")], null, Ct);
        async Task<string> KeptAsync() { await house.TakeUpAsync(Ct); return foyer.Front.Services.GetRequiredService<Foyer.Host.Home.SettingsReader>().Kept.Says(order, Foyer.Host.Home.From.Household)!.Value!; }

        var said = (await outside.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == order);
        Assert.Equal("beta,alpha", said.GetProperty("value").GetString());
        (await outside.PutAsJsonAsync("/v1/settings/" + order, new { value = "alpha,beta" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("chores,alpha,beta", await KeptAsync());
        foreach (var path in new[] { "/v1/settings", "/v1/people/me/settings" }) Assert.DoesNotContain("chores", await outside.GetStringAsync(path, Ct), StringComparison.OrdinalIgnoreCase);
        var history = (await outside.GetFromJsonAsync<JsonElement>("/v1/setting-changes?id=" + order, Ct)).GetRawText();
        Assert.Contains("Beta, Alpha", history, StringComparison.Ordinal);
        Assert.DoesNotContain("chores", history, StringComparison.OrdinalIgnoreCase);
        // Put back by what they were shown.
        (await outside.PostAsJsonAsync($"/v1/settings/{order}:reset", new { chosen = "alpha,beta" }, Ct)).EnsureSuccessStatusCode();
        Assert.Contains("Chores", await alex.GetStringAsync("/settings/shared", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_part_down_the_households_ticks_are_there_alone()
    {
        await using var foyer = await StartAsync(split: true);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        await foyer.StopOneAsync("chores");
        var rota = await ReadAsync(parent, Rota);
        Assert.True(Is(rota, "subjectsUnavailable"));
        Assert.False(rota.TryGetProperty("subjects", out var none) && none.GetArrayLength() > 0);
        Assert.Contains("while Chores is running", await alex.GetStringAsync("/settings/apps/chores", Ct));
        Assert.Equal(HttpStatusCode.BadRequest, await SetAsync(parent, Rota, new { subject = "1", on = false }));
        Assert.Equal(HttpStatusCode.OK, await SetAsync(parent, Rota, new { on = false }));

        // Taken up as it starts.
        await foyer.StartOneAsync("chores");
        await Arrangement.SettleAsync();
        Assert.Equal("false", await parent.GetStringAsync("/chores/v1/on?feature=" + Rota, Ct));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_child_whos_gone_takes_what_was_chosen_along(bool split)
    {
        await using var foyer = await StartAsync(split);
        using var parent = await foyer.ApiAsync("parent");
        foreach (var child in new[] { "1", "2" }) await SetAsync(parent, Rota, new { subject = child, on = false });
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await KeptOddly.SetAsync(foyer.Database, "alpha.thing", "false", level: 5, subject: "1");
        (await parent.PostAsync("/chores/v1/gone?child=1", null, Ct)).EnsureSuccessStatusCode();
        await using var left = data.CreateCommand("SELECT string_agg(setting || ' ' || subject, ', ' ORDER BY setting) FROM home.setting_values WHERE level = 5 AND value IS NOT NULL");
        Assert.Equal("alpha.thing 1, chores.rota 2", await left.ExecuteScalarAsync(Ct));
        Assert.Equal("true", await parent.GetStringAsync($"/chores/v1/on?feature={Rota}&child=1", Ct));
        Assert.Equal(HttpStatusCode.NotFound, await SetAsync(parent, Rota, new { subject = "1", on = false }));
    }

    /// <summary>Logged on a phone with no connection, and sent once it's off: refused in a way the phone's queue keeps it, and taken when it's on again.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Something_waiting_on_a_phone_is_refused_so_that_its_kept(bool split)
    {
        await using var foyer = await StartAsync(split);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        await SetAsync(parent, Rota, new { on = false });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "false");
        var token = TokenField().Match(await alex.GetStringAsync("/settings/apps/chores", Ct)).Groups[1].Value;
        var id = Guid.NewGuid().ToString();
        async Task<HttpResponseMessage> SendAsync(bool queued)
        {
            using var sent = new HttpRequestMessage(HttpMethod.Post, "/chores/rota/add") { Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("text", "Robin: bath")]) };
            if (queued) sent.Headers.Add("X-Foyer-Change", id);
            return await alex.SendAsync(sent, Ct);
        }

        Assert.Equal("/?error=Rota%20is%20turned%20off%20in%20Foyer%27s%20settings.&keep=1", (await SendAsync(queued: true)).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(queued: false)).StatusCode);
        await SetAsync(parent, Rota, new { on = true });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "true");
        Assert.Equal("/chores/jobs", (await SendAsync(queued: true)).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(queued: true)).StatusCode);
        Assert.Single(Regex.Matches(await parent.GetStringAsync(Turns, Ct), "bath"));
    }

    /// <summary>Sent and saved, and the answer lost on the way back: turning the feature off since doesn't have the phone say it never went. Only its sender is told so.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_was_saved_before_it_was_turned_off_isnt_called_unsent(bool split)
    {
        await using var foyer = await StartAsync(split);
        var (alex, sam, robin) = (await foyer.SignInAsync("alex"), await foyer.SignInAsync("sam"), await foyer.SignInAsync("child-robin"));
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        async Task<string> SendAsync(HttpClient browser, string id)
        {
            var token = TokenField().Match(await browser.GetStringAsync("/chores/jobs", Ct)).Groups[1].Value;
            using var sent = new HttpRequestMessage(HttpMethod.Post, "/chores/rota/add") { Content = new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("text", "Robin: bath")]), Headers = { { "X-Foyer-Change", id } } };
            var answer = await browser.SendAsync(sent, Ct);
            return $"{(int)answer.StatusCode} {answer.Headers.Location?.OriginalString.Split('?')[^1]}";
        }

        async Task<HttpStatusCode> CallAsync(HttpClient api, string id)
        {
            using var sent = new HttpRequestMessage(HttpMethod.Post, Turns) { Content = JsonContent.Create(new { text = "Juno: bins" }), Headers = { { "X-Foyer-Change", id } } };
            return (await api.SendAsync(sent, Ct)).StatusCode;
        }

        var (form, call) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        Assert.Equal("302 /chores/jobs", await SendAsync(alex, form));
        Assert.Equal(HttpStatusCode.OK, await CallAsync(parent, call));
        await SetAsync(parent, Rota, new { on = false });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "false");

        const string Off = "302 error=Rota%20is%20turned%20off%20in%20Foyer%27s%20settings.&keep=1";
        for (var i = 0; i < 2; i++) Assert.Equal("204 ", await SendAsync(alex, form));
        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(parent, call));
        Assert.Equal(Off, await SendAsync(alex, Guid.NewGuid().ToString()));
        // Another's id is answered as one never seen, on a page or the API.
        Assert.Equal(Off, await SendAsync(sam, form));
        Assert.Equal(HttpStatusCode.BadRequest, await CallAsync(parent, form));
        // Signed out, not permitted and closed still come first.
        using var signedOut = new HttpClient { BaseAddress = foyer.Address };
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(signedOut, call));
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(child, call));
        await parent.PutAsJsonAsync("/v1/parts/chores", new { on = true, adultsOnly = true }, Ct);
        await Arrangement.SettleAsync();
        using var closed = new HttpRequestMessage(HttpMethod.Post, "/chores/rota/add") { Content = new FormUrlEncodedContent([new("text", "Robin: bath")]), Headers = { { "X-Foyer-Change", form } } };
        Assert.Equal(HttpStatusCode.NotFound, (await robin.SendAsync(closed, Ct)).StatusCode);

        // On again, it's still the one that was saved.
        await SetAsync(parent, Rota, new { on = true });
        await UntilAsync(parent, "/chores/v1/on?feature=" + Rota, "true");
        Assert.Equal("204 ", await SendAsync(alex, form));
        Assert.Single(Regex.Matches(await parent.GetStringAsync(Turns, Ct), "bath"));
    }

    /// <summary>Saved before Foyer noted whose a change was: still answered as done, since doing it twice is worse.</summary>
    [Fact]
    public async Task A_change_from_before_senders_were_kept_is_still_done()
    {
        await using var foyer = await StartAsync(split: false);
        using var parent = await foyer.ApiAsync("parent");
        var id = Guid.NewGuid();
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        await using (var older = data.CreateCommand($"INSERT INTO home.sent_changes (id, received_at) VALUES ('{id}', now())")) await older.ExecuteNonQueryAsync(Ct);
        await SetAsync(parent, Rota, new { on = false });
        var alex = await foyer.SignInAsync("alex");
        using var sent = new HttpRequestMessage(HttpMethod.Post, "/chores/rota/add") { Content = new FormUrlEncodedContent([new("text", "Robin: bath")]), Headers = { { "X-Foyer-Change", id.ToString() } } };
        Assert.Equal(HttpStatusCode.NoContent, (await alex.SendAsync(sent, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_part_with_no_features_sees_no_change()
    {
        await using var foyer = await StartAsync(split: false);
        var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        var before = await alex.GetStringAsync("/alpha/plan", Ct);
        await SetAsync(parent, Rota, new { on = false });
        Assert.Equal(Without(before), Without(await alex.GetStringAsync("/alpha/plan", Ct)));
        Assert.DoesNotContain("What's used in Alpha", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps/alpha", Ct)));
        Assert.Contains("What's used in Chores", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings/apps/chores", Ct)));
        Assert.DoesNotContain("alpha.", await parent.GetStringAsync("/v1/features", Ct));

        static string Without(string page) => TokenField().Replace(page, "");
    }
}
