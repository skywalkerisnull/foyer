using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Foyer.Tests;

/// <summary>ADR-0007: an adult says what each person may open and do, and it holds wherever a part runs.</summary>
public sealed class AccessTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    [Theory, MemberData(nameof(Both))]
    public async Task A_permission_is_given_and_taken_away_per_person(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        // To begin with: what the part says of children.
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await child.PostAsJsonAsync("/alpha/v1/notes", "one", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await parent.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);

        var id = (await child.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        var changed = await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.menu"] = true, ["alpha.notes"] = false } }, Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await child.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/alpha/v1/notes", "two", Ct)).StatusCode);
        // Theirs to see, and nobody else's to change or, for a child, to ask about.
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.notes"] = true } }, Ct)).StatusCode);
        var other = (await parent.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, (await child.GetAsync($"/v1/people/{other}/access", Ct)).StatusCode);
    }

    /// <summary>What's known of the parts is kept from when it was asked for: a slow answer from before a part was closed holds no longer than a quick one.</summary>
    [Fact]
    public async Task A_part_closed_while_its_answer_is_on_its_way_isnt_open_for_longer()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
        await Arrangement.SettleAsync();

        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var holder = await data.OpenConnectionAsync(Ct);
        // The parts are read before who may open them, so the answer waits here with the parts as they were.
        await using var held = await holder.BeginTransactionAsync(Ct);
        await using (var take = new NpgsqlCommand("LOCK TABLE home.person_access IN ACCESS EXCLUSIVE MODE", holder, held)) await take.ExecuteNonQueryAsync(Ct);
        var slow = alex.GetAsync("/beta/week", Ct);
        await using (var waits = data.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_locks WHERE NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND relation = 'home.person_access'::regclass)"))
        {
            for (var tries = 0; !(bool)(await waits.ExecuteScalarAsync(Ct))!; tries++)
            {
                Assert.True(tries < 100, "Nothing asked who may open it.");
                await Task.Delay(10, Ct);
            }
        }

        // As another container would.
        await using (var close = data.CreateCommand("UPDATE home.parts SET is_on = false WHERE id = 'beta'")) Assert.Equal(1, await close.ExecuteNonQueryAsync(Ct));
        var settled = Arrangement.SettleAsync();
        await Task.Delay(800, Ct);
        await held.CommitAsync(Ct);
        await slow;
        await settled;
        Assert.NotEqual(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_closed_to_one_adult_isnt_there_for_them_and_is_for_the_other(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        var gran = await foyer.SignInAsync("gran");
        using var api = await foyer.ApiAsync("parent");
        var people = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("id").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await gran.GetAsync("/beta/week", Ct)).StatusCode);

        await api.PatchAsJsonAsync($"/v1/people/{people["gran"]}/access", new { changes = new Dictionary<string, bool> { ["beta"] = false } }, Ct);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await gran.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.DoesNotContain("/beta/", await gran.GetStringAsync("/", Ct));
        Assert.DoesNotContain("insurance", await gran.GetStringAsync("/attention", Ct));
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.Contains("/beta/", await alex.GetStringAsync("/", Ct));
        // Still in Settings: an adult manages the parts, their own to open or not.
        Assert.Contains("Beta", await gran.GetStringAsync("/settings/apps", Ct));
    }

    [Fact]
    public async Task What_cant_be_allowed_is_refused_and_nothing_else_is_changed()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        var id = (await child.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        foreach (var wrong in (string[])["alpha.nothing", "people"])
        {
            var answer = await parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { ["alpha.menu"] = true, [wrong] = true } }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        }

        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsync("/alpha/v1/menu", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
    }

    /// <summary>Put back to what's usual, nothing is kept: someone whose sign-in changes from adult to child has what a child has.</summary>
    [Fact]
    public async Task A_choice_put_back_is_no_choice_and_a_no_waits_for_the_part_to_open()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var parent = await foyer.ApiAsync("parent");
        using var child = await foyer.ApiAsync("child");
        Task<HttpResponseMessage> Say(string id, string what, bool on) => parent.PatchAsJsonAsync($"/v1/people/{id}/access", new { changes = new Dictionary<string, bool> { [what] = on } }, Ct);
        async Task<string> Me(HttpClient api) => (await api.GetFromJsonAsync<JsonElement>("/v1/people/me/access", Ct)).GetProperty("personId").GetString()!;
        async Task<long> Rows()
        {
            await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
            await using var c = data.CreateCommand("SELECT count(*) FROM home.person_access");
            return (long)(await c.ExecuteScalarAsync(Ct))!;
        }

        var (adult, robin) = (await Me(parent), await Me(child));
        await Say(adult, "alpha.menu", false);
        Assert.Equal(1, await Rows());
        await Say(adult, "alpha.menu", true);
        Assert.Equal(0, await Rows());

        // Beta is for adults only. One child can be let in alone, and a no holds when it's opened to children.
        Assert.Equal(HttpStatusCode.OK, (await Say(robin, "beta", true)).StatusCode);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Say(robin, "beta", false)).StatusCode);
        (await parent.PutAsJsonAsync("/v1/parts/beta", new { adultsOnly = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
        await Say(robin, "beta", true);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_persons_page_has_a_switch_for_each_and_pages_follow_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var robin = await foyer.SignInAsync("child-robin");
        Assert.DoesNotContain("Change the menu", await robin.GetStringAsync("/alpha/notes", Ct));
        using var api = await foyer.ApiAsync("parent");
        var id = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().First(p => p.GetProperty("name").GetString()!.StartsWith("child", StringComparison.Ordinal)).GetProperty("id").GetString()!;
        var page = await alex.GetStringAsync("/people/" + id, Ct);
        Assert.Contains("Change the menu", page);
        Assert.Contains("Adults can open it, and a child", page);

        var token = System.Text.RegularExpressions.Regex.Match(page, "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;
        var saved = await alex.PostAsync("/people/access", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("id", id), new("shown", "alpha"), new("was", "alpha"), new("on", "alpha"), new("shown", "alpha.menu"), new("on", "alpha.menu"), new("shown", "alpha.notes")]), Ct);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        await Arrangement.SettleAsync();
        Assert.Contains("Change the menu", await robin.GetStringAsync("/alpha/notes", Ct));
        // Notes were off when that page was drawn, and off when it was sent: whatever's been said since stays.
        Assert.EndsWith("?saved=1#access", saved.Headers.Location!.OriginalString);
        var notes = (await api.GetFromJsonAsync<JsonElement>($"/v1/people/{id}/access", Ct)).GetProperty("parts")[0].GetProperty("permissions")[0];
        Assert.True(notes.GetProperty("allowed").GetBoolean());
    }

    /// <summary>A part that starts closed: not there for any adult, whoever comes first, until someone the server names lets themselves in, and then others.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task A_part_that_starts_closed_opens_only_to_those_let_in(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, () => [new StandIns.Alpha(), new StandIns.Beta { Info = new StandIns.Beta().Info with { StartsClosed = true, Permissions = [new("beta.secret", "Sees what it is", "X.")] } }], null, "--Home:FirstIn=nobody@example.org, Alex");
        var gran = await foyer.SignInAsync("gran");
        var alex = await foyer.SignInAsync("alex");
        var robin = await foyer.SignInAsync("child-robin");
        var ids = await PeopleAsync(foyer);
        async Task<bool> In(HttpClient who)
        {
            await Arrangement.SettleAsync();
            return (await who.GetAsync("/beta/week", Ct)).StatusCode == HttpStatusCode.OK;
        }

        Assert.False(await In(gran));
        Assert.False(await In(alex));
        // What's said of someone to themselves is that it's there to be let in to, and not what can be done in it.
        using var parent = await foyer.ApiAsync("parent");
        var mine = await parent.GetStringAsync("/v1/people/me/access", Ct);
        Assert.Contains("\"beta\"", mine);
        Assert.DoesNotContain("beta.secret", mine);

        Assert.DoesNotContain("/beta/", await alex.GetStringAsync("/", Ct));
        Assert.DoesNotContain("insurance", await alex.GetStringAsync("/attention", Ct));

        // Gran came first and isn't named: not herself, not another, not by opening it wider.
        Assert.Contains("changed=", await SayAsync(gran, ids["gran"], "beta", true));
        Assert.Contains("changed=", await SayAsync(gran, ids["alex"], "beta", true));
        Assert.Contains("error=", await WhoAsync(gran, "adults"));
        Assert.Contains("settings say who may let themselves in", await gran.GetStringAsync("/settings/apps", Ct));
        Assert.False(await In(gran));

        Assert.Contains("Let yourself in", await alex.GetStringAsync("/settings/apps", Ct));
        Assert.Contains("changed=", await SayAsync(alex, ids["gran"], "beta", true));
        Assert.Contains("saved=1", await SayAsync(alex, ids["alex"], "beta", true));
        Assert.True(await In(alex));

        // Someone who isn't in can't change it, nor remove someone who is; the last one in stays.
        Assert.Contains("changed=", await SayAsync(gran, ids["gran"], "beta", true));
        Assert.Contains("changed=", await SayAsync(gran, ids["alex"], "beta", false));
        await gran.PostAsync("/people/remove", new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(gran, "/people/" + ids["alex"])), new("id", ids["alex"])]), Ct);
        Assert.True((await PeopleAsync(foyer)).ContainsKey("alex"));
        Assert.Contains("changed=", await SayAsync(alex, ids["alex"], "beta", false));
        Assert.True(await In(alex));

        // One child, and nobody else.
        Assert.Contains("saved=1", await SayAsync(alex, ids["child-robin"], "beta", true));
        Assert.True(await In(robin));
        Assert.False(await In(gran));

        Assert.Contains("saved=1", await SayAsync(alex, ids["gran"], "beta", true));
        Assert.True(await In(gran));
        Assert.Contains("child-robin was let in by alex", await gran.GetStringAsync("/settings/apps/beta", Ct));
        Assert.Contains("saved=1", await SayAsync(gran, ids["alex"], "beta", false));
        Assert.False(await In(alex));
        Assert.Contains("alex was put out by gran", await gran.GetStringAsync("/settings/apps/beta", Ct));
        Assert.DoesNotContain("was put out by", await alex.GetStringAsync("/settings/apps/beta", Ct));
        Assert.Contains("saved=1", await SayAsync(gran, JsonDocument.Parse(mine).RootElement.GetProperty("personId").GetString()!, "beta", true));
        Assert.Contains("beta.secret", await parent.GetStringAsync("/v1/people/me/access", Ct));
    }

    /// <summary>The ways round it: someone else's name, both going at once, the only one in gone, and a child's sign-in where an adult's was.</summary>
    [Fact]
    public async Task A_closed_part_has_no_way_round_and_a_way_back()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, () => [new StandIns.Alpha(), new StandIns.Beta { Info = new StandIns.Beta().Info with { StartsClosed = true, NoChildren = true } }], null, "--Home:FirstIn=alex");
        var alex = await foyer.SignInAsync("alex");
        var gran = await foyer.SignInAsync("gran");
        var sam = await foyer.SignInAsync("sam");
        using var api = await foyer.ApiAsync("parent");
        (await api.PostAsJsonAsync("/v1/people", new { name = "Pat", role = "HOUSEHOLD_ROLE_ADULT" }, Ct)).EnsureSuccessStatusCode();
        var ids = await PeopleAsync(foyer);
        await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
        async Task<long> SqlAsync(string sql)
        {
            await using var c = data.CreateCommand(sql);
            return await c.ExecuteScalarAsync(Ct) as long? ?? 0;
        }

        async Task<HttpStatusCode> WeekAsync(HttpClient who)
        {
            await Arrangement.SettleAsync();
            return (await who.GetAsync("/beta/week", Ct)).StatusCode;
        }

        async Task RemoveAsync(HttpClient who, string name)
        {
            var token = await TokenAsync(who, "/people/" + ids[name]);
            await who.PostAsync("/people/remove", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("id", ids[name])]), Ct);
        }

        Assert.Contains("saved=1", await SayAsync(alex, ids["alex"], "beta", true));
        // Pat is a name nobody has signed in by: whoever did would have the place.
        Assert.Contains("changed=", await SayAsync(alex, ids["Pat"], "beta", true));
        // Who's in isn't an outsider's to know, and a no isn't theirs to wipe out.
        Assert.DoesNotContain("Beta", System.Text.RegularExpressions.Regex.Match(await gran.GetStringAsync("/people/" + ids["alex"], Ct), "id=\"access\".*?</section>", System.Text.RegularExpressions.RegexOptions.Singleline).Value);
        Assert.Contains("saved=1", await SayAsync(alex, ids["sam"], "beta", true));
        Assert.Contains("saved=1", await SayAsync(alex, ids["sam"], "beta", false));
        await RemoveAsync(gran, "sam");
        Assert.Equal(1, await SqlAsync("SELECT count(*) FROM home.people WHERE name = 'sam'"));

        // Nobody signs in as Pat: with Pat gone, one removed comes back as someone new without being asked who they are.
        await SqlAsync("DELETE FROM home.people WHERE name = 'Pat'");
        // Two who are in, removing each other at once: one stays.
        Assert.Contains("saved=1", await SayAsync(alex, ids["sam"], "beta", true));
        await Task.WhenAll(RemoveAsync(alex, "sam"), RemoveAsync(sam, "alex"));
        Assert.Equal(1, await SqlAsync("SELECT count(*) FROM home.person_access WHERE what = 'beta' AND allowed"));

        // The only one in never comes back. The one the server names lets themselves in, and nobody else does.
        await SqlAsync("DELETE FROM home.person_access");
        await SqlAsync($"INSERT INTO home.person_access VALUES ('{ids["gran"]}', 'beta', true, now())");
        await foyer.SignInAsync("alex");
        await foyer.SignInAsync("sam");
        ids = await PeopleAsync(foyer);
        Assert.Contains("changed=", await SayAsync(sam, ids["sam"], "beta", true));
        await Arrangement.SettleAsync();
        Assert.Contains("Let yourself in", await alex.GetStringAsync("/settings/apps", Ct));
        Assert.Contains("saved=1", await SayAsync(alex, ids["alex"], "beta", true));
        Assert.Equal(HttpStatusCode.OK, await WeekAsync(alex));

        // Let in as an adult, and since then a child: not in, and what was said is gone at the next sign-in.
        var robin = await foyer.SignInAsync("child-robin");
        ids = await PeopleAsync(foyer);
        await SqlAsync($"INSERT INTO home.person_access VALUES ('{ids["child-robin"]}', 'beta', true, now())");
        Assert.Equal(HttpStatusCode.NotFound, await WeekAsync(robin));
        await SqlAsync("UPDATE home.people SET signed_in_as_adult = true WHERE name = 'child-robin'");
        await foyer.SignInAsync("child-robin");
        Assert.Equal(0, await SqlAsync($"SELECT count(*) FROM home.person_access WHERE person_id = '{ids["child-robin"]}'"));

        // Opened to adults again, no adult's yes is left behind.
        Assert.EndsWith("/settings/apps?saved=part-beta#part-beta", await WhoAsync(alex, "adults"));
        Assert.Equal(0, await SqlAsync("SELECT count(*) FROM home.person_access WHERE allowed"));
    }

    [Fact]
    public async Task Closing_a_part_to_all_but_those_let_in_keeps_the_adults_who_could_open_it()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var sam = await foyer.SignInAsync("sam");
        await WhoAsync(alex, "let-in");
        var gran = await foyer.SignInAsync("gran");
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sam.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await gran.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.EndsWith("/settings/apps?saved=part-beta#part-beta", await WhoAsync(sam, "adults"));
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await gran.GetAsync("/beta/week", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_part_not_ready_for_children_isnt_offered_for_them()
    {
        await using var foyer = await Arrangement.StartAsync(services, false, null, () => [new StandIns.Alpha(), new StandIns.Beta { Info = new StandIns.Beta().Info with { NoChildren = true } }], null);
        var alex = await foyer.SignInAsync("alex");
        await foyer.SignInAsync("child-robin");
        var robin = (await PeopleAsync(foyer))["child-robin"];
        Assert.Contains("changed=", await SayAsync(alex, robin, "beta", true));
        Assert.Contains("error=", await WhoAsync(alex, "everyone"));
        Assert.DoesNotContain("name=\"shown\" value=\"beta\"", await alex.GetStringAsync("/people/" + robin, Ct));
    }

    private static async Task<Dictionary<string, string>> PeopleAsync(Arrangement foyer)
    {
        using var api = await foyer.ApiAsync("parent");
        return (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("id").GetString()!);
    }

    private static async Task<string> TokenAsync(HttpClient who, string page) =>
        System.Text.RegularExpressions.Regex.Match(await who.GetStringAsync(page, Ct), "__RequestVerificationToken\" value=\"([^\"]+)").Groups[1].Value;

    /// <summary>Moves one switch on someone's page, and says where that led.</summary>
    private static async Task<string> SayAsync(HttpClient adult, string person, string what, bool on)
    {
        List<KeyValuePair<string, string>> form = [new("__RequestVerificationToken", await TokenAsync(adult, "/people/" + person)), new("id", person), new("shown", what), new(on ? "on" : "was", what)];
        return (await adult.PostAsync("/people/access", new FormUrlEncodedContent(form), Ct)).Headers.Location!.OriginalString;
    }

    private static async Task<string> WhoAsync(HttpClient adult, string who) =>
        (await adult.PostAsync("/settings/part", new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(adult, "/settings")), new("id", "beta"), new("on", "true"), new("who", who)]), Ct)).Headers.Location!.OriginalString;
}
