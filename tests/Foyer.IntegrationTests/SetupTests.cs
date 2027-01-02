using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Foyer.Chores;
using Foyer.Host.Data;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>Setting Foyer up (ADR-0026): what's asked, what an answer does, and who may give one. In both arrangements.</summary>
public sealed class SetupTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    private static async Task<JsonElement> SetupAsync(HttpClient api) => await api.GetFromJsonAsync<JsonElement>("/v1/setup", Ct);
    private static JsonElement Area(JsonElement setup, string id) => setup.GetProperty("areas").EnumerateArray().Single(a => a.GetProperty("id").GetString() == id);
    private static string Said(JsonElement setup, string what) => setup.TryGetProperty(what, out var v) ? v.ToString() : "";
    private static async Task<string> PageAsync(HttpClient browser, string path) => WebUtility.HtmlDecode(await browser.GetStringAsync(path, Ct));
    private static Task<HttpResponseMessage> PostAsync(HttpClient browser, string to, params (string, string)[] fields) => ConnectionTests.PostAsync(browser, to, fields);

    [Theory, MemberData(nameof(Both))]
    public async Task A_new_home_is_walked_through_the_basics(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var alex = await foyer.SignInAsync("alex");
        using var api = await foyer.ApiAsync("parent");
        Assert.Contains("Set up Foyer</h2>", await PageAsync(alex, "/"), StringComparison.Ordinal);

        // All on, as they start, and nothing ticked: nobody has chosen.
        var page = await PageAsync(alex, "/setup/apps");
        Assert.Contains("value=\"alpha\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain(" checked", page[page.IndexOf("action=\"/setup/apps\"", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Equal("home.apps", Said(await SetupAsync(api), "next"));

        // None at all is a slip, and changes nothing.
        var none = await PostAsync(alex, "/setup/apps", ("shown", "alpha"), ("shown", "beta"), ("was", "alpha"), ("was", "beta"));
        Assert.Contains("Tick at least one", await PageAsync(alex, none.Headers.Location!.ToString()), StringComparison.Ordinal);
        Assert.Equal("home.apps", Said(await SetupAsync(api), "next"));

        // Each answer goes to the next question.
        var apps = await PostAsync(alex, "/setup/apps", ("shown", "alpha"), ("shown", "beta"), ("was", "alpha"), ("was", "beta"), ("on", "alpha"));
        Assert.Equal("/setup/people", apps.Headers.Location!.ToString());
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/alpha/plan", Ct)).StatusCode);
        Assert.Contains(" checked", await PageAsync(alex, "/setup/apps"), StringComparison.Ordinal);

        Assert.Equal("/setup/place", (await PostAsync(alex, "/setup/people")).Headers.Location!.ToString());
        Assert.Equal("/setup", (await PostAsync(alex, "/setup/place", ("zone", "Australia/Perth"), ("zoneWas", "Australia/Brisbane"), ("emergency", "000"), ("emergencyWas", "000"))).Headers.Location!.ToString());
        var done = await SetupAsync(api);
        Assert.Equal(("3", "4", "home.phone"), (Said(done, "done"), Said(done, "total"), Said(done, "next")));
        Assert.Contains("Perth time", Said(Area(done, "home.place"), "about"), StringComparison.Ordinal);
        Assert.Equal("alex", Said(Area(done, "home.apps").GetProperty("steps")[0], "saidBy"));
        // What was answered is where it's always been.
        Assert.Contains("Australia/Perth", await api.GetStringAsync("/v1/settings", Ct), StringComparison.Ordinal);
        // All that's left is theirs: a phone to be told things on. They'd rather not, and that's only theirs.
        Assert.Contains("Next in setup: This phone", await PageAsync(alex, "/"), StringComparison.Ordinal);
        await PostAsync(alex, "/setup/step", ("id", "home.phone"), ("state", "NotForUs"));
        Assert.DoesNotContain("/setup/shown", await PageAsync(alex, "/"), StringComparison.Ordinal);
        Assert.Contains("everything for now", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        Assert.Equal("home.phone", Said(await SetupAsync(api), "next"));
        await PostAsync(alex, "/setup/step", ("id", "home.phone"), ("state", "Unspecified"));
        Assert.Contains("Next in setup: This phone", await PageAsync(alex, "/"), StringComparison.Ordinal);

        // Turned back on from setup: nothing of it was lost, and what wasn't moved isn't touched.
        await PostAsync(alex, "/setup/apps", ("shown", "alpha"), ("shown", "beta"), ("was", "alpha"), ("on", "alpha"), ("on", "beta"));
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/beta/week", Ct)).StatusCode);
    }

    [Fact]
    public async Task An_answer_changes_only_what_was_moved_on_its_form()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var api = await foyer.ApiAsync("parent");
        // While the form was open, another adult turned beta off.
        (await api.PutAsJsonAsync("/v1/parts/beta", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await PostAsync(alex, "/setup/apps", ("shown", "alpha"), ("shown", "beta"), ("was", "alpha"), ("was", "beta"), ("on", "alpha"), ("on", "beta"));
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync("/beta/week", Ct)).StatusCode);

        var wrong = await PostAsync(alex, "/setup/place", ("zone", "Nowhere/Else"), ("zoneWas", "Australia/Brisbane"));
        Assert.StartsWith("/setup/place?error=", wrong.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("1", Said(Area(await SetupAsync(api), "home.place"), "toGo"));
    }

    /// <summary>Somebody away from home agrees with the page. What's true of their phone isn't true of the home.</summary>
    [Fact]
    public async Task Doing_setup_away_from_home_doesnt_move_the_homes_clock()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var api = await foyer.ApiAsync("parent");
        static string Picked(string page) => System.Text.RegularExpressions.Regex.Match(page, "<option value=\"([^\"]+/[^\"]+)\" selected").Groups[1].Value;
        async Task<string> HomesAsync() => (await api.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "home.time_zone").GetProperty("value").GetString()!;
        await PostAsync(alex, "/time-zone/device", ("zone", "Australia/Perth"));

        // Nobody has said a thing: the phone's the best guess, and there's nothing else to offer.
        var page = await PageAsync(alex, "/setup/place");
        Assert.Equal("Australia/Perth", Picked(page));
        Assert.DoesNotContain("This phone says", page, StringComparison.Ordinal);

        // With its town said, it's the home's that's chosen and saved, as it is everywhere else in Foyer.
        (await api.PutAsJsonAsync("/v1/weather/place", new { latitude = -28.0, longitude = 153.0, town = "Gullhaven" }, Ct)).EnsureSuccessStatusCode();
        page = await PageAsync(alex, "/setup/place");
        Assert.Equal("Australia/Brisbane", Picked(page));
        Assert.Contains("This phone says Perth, ", page, StringComparison.Ordinal);
        await PostAsync(alex, "/setup/place", ("zone", Picked(page)), ("zoneWas", "Australia/Brisbane"), ("emergency", "000"), ("emergencyWas", "000"));
        Assert.Equal("Australia/Brisbane", await HomesAsync());

        // Said by a press of its own, it's the phone's, and there's nothing left to offer.
        Assert.Contains("/setup/place?saved=zone", (await PostAsync(alex, "/setup/place/zone", ("zone", "Australia/Perth"))).Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("Australia/Perth", await HomesAsync());
        Assert.DoesNotContain("This phone says", await PageAsync(alex, "/setup/place"), StringComparison.Ordinal);

        // The zone alone said, and the phone somewhere else again.
        (await api.DeleteAsync("/v1/weather/place", Ct)).EnsureSuccessStatusCode();
        await PostAsync(alex, "/time-zone/device", ("zone", "Australia/Sydney"));
        Assert.Equal("Australia/Perth", Picked(await PageAsync(alex, "/setup/place")));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_part_asks_what_it_needs_while_its_on(bool split)
    {
        // One for each server it's started in.
        var chores = new System.Collections.Concurrent.ConcurrentBag<ChoresPart>();
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () =>
        {
            var part = new ChoresPart();
            part.ToSettle.AddRange([new("chores.rota_set", "Whose turn is it?", "Nobody has said", "/chores/rota", Feature: ChoresPart.Rota), new("chores.list", "Your jobs", "Look through them", "/chores/jobs", BySaying: true)]);
            chores.Add(part);
            return [new Alpha(), part];
        }, null);
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        Assert.Equal(("2", "Whose turn is it?"), (Said(Area(await SetupAsync(api), "chores"), "toGo"), Said(Area(await SetupAsync(api), "chores"), "about")));
        Assert.Contains("Each app", await PageAsync(alex, "/setup"), StringComparison.Ordinal);

        // Said by hand where nothing shows it, and not where the part can see for itself.
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PutAsJsonAsync("/v1/setup/steps/chores.rota_set", new { state = "SETUP_STATE_DONE" }, Ct)).StatusCode);
        (await api.PutAsJsonAsync("/v1/setup/steps/chores.list", new { state = "SETUP_STATE_DONE" }, Ct)).EnsureSuccessStatusCode();
        await PostAsync(alex, "/setup/step", ("id", "chores.rota_set"), ("state", "NotForUs"));
        Assert.Equal("", Said(Area(await SetupAsync(api), "chores"), "toGo").Trim('0'));
        Assert.Contains("Ask again", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        await PostAsync(alex, "/setup/step", ("id", "chores.rota_set"), ("state", "Unspecified"));
        Assert.Equal("1", Said(Area(await SetupAsync(api), "chores"), "toGo"));

        // With the feature off it isn't asked, and with the part off nothing of it is. What was said is kept.
        (await api.PutAsJsonAsync("/v1/settings/chores.rota", new { value = "false" }, Ct)).EnsureSuccessStatusCode();
        for (var i = 0; i < 40 && Area(await SetupAsync(api), "chores").GetProperty("steps").GetArrayLength() > 1; i++) await Task.Delay(150, Ct);
        Assert.Equal(1, Area(await SetupAsync(api), "chores").GetProperty("steps").GetArrayLength());
        (await api.PutAsJsonAsync("/v1/parts/chores", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.DoesNotContain(" chores", string.Join(' ', (await SetupAsync(api)).GetProperty("areas").EnumerateArray().Select(a => " " + Said(a, "id"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PutAsJsonAsync("/v1/setup/steps/chores.list", new { state = "SETUP_STATE_DONE" }, Ct)).StatusCode);
        (await api.PutAsJsonAsync("/v1/parts/chores", new { on = true }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal("SETUP_STATE_DONE", Said(Area(await SetupAsync(api), "chores").GetProperty("steps")[0], "state"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Setup_is_for_adults(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var child = await foyer.SignInAsync("child-robin");
        using var api = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync("/v1/setup", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PutAsJsonAsync("/v1/setup/steps/home.apps", new { state = "SETUP_STATE_DONE" }, Ct)).StatusCode);
        foreach (var page in new[] { "/setup", "/setup/apps", "/setup/people", "/setup/place" }) Assert.NotEqual(HttpStatusCode.OK, (await child.GetAsync(page, Ct)).StatusCode);
        Assert.DoesNotContain("href=\"/setup\"", await PageAsync(child, "/"), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, (await PostAsync(child, "/setup/apps", ("shown", "alpha"), ("was", "alpha"), ("on", "beta"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/alpha/plan", Ct)).StatusCode);

        // No form goes through without its token.
        using var alex = await foyer.SignInAsync("alex");
        foreach (var to in new[] { "/setup/apps", "/setup/people", "/setup/place", "/setup/place/zone", "/setup/step", "/setup/look", "/setup/shown", "/weather/place/house", "/weather/place/stop", "/weather/place/town" })
            Assert.Equal(HttpStatusCode.BadRequest, (await alex.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("on", "true"), KeyValuePair.Create("id", "home.apps"), KeyValuePair.Create("state", "Done"), KeyValuePair.Create("zone", "UTC")]), Ct)).StatusCode);
    }

    [Fact]
    [Setting("home.setup_shown")]
    public async Task Home_stops_saying_whats_next_when_its_put_away()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Stop showing this", await PageAsync(alex, "/"), StringComparison.Ordinal);
        Assert.Equal("/", (await PostAsync(alex, "/setup/shown", ("on", "false"))).Headers.Location!.ToString());
        Assert.DoesNotContain("Stop showing this", await PageAsync(alex, "/"), StringComparison.Ordinal);
        // Still in the menu, and it can be put back.
        Assert.Contains("href=\"/setup\"", await PageAsync(alex, "/"), StringComparison.Ordinal);
        Assert.Contains("Show it on Home", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        await PostAsync(alex, "/setup/shown", ("on", "true"));
        Assert.Contains("Stop showing this", await PageAsync(alex, "/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Who_lives_here_says_how_each_gets_in_and_promises_no_invitation()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var api = await foyer.ApiAsync("parent");
        foreach (var (name, role, never) in new[] { ("Robin", 1, false), ("Kit", 2, true) }) (await api.PostAsJsonAsync("/v1/people", new { name, role, neverSignsIn = never }, Ct)).EnsureSuccessStatusCode();
        var page = await PageAsync(alex, "/setup/people");
        foreach (var words in new[] { "Adult, you", "Adult, hasn’t signed in yet", "Child, only in the records", "can’t send an invitation", ">localhost</strong>", "Foyer asks which of you they are" }) Assert.Contains(words, page, StringComparison.Ordinal);
        Assert.Contains(foyer.Address.ToString().TrimEnd('/'), page, StringComparison.Ordinal);
        Assert.Contains("href=\"/setup/people\">Cancel", await PageAsync(alex, "/people/new?setup=true"), StringComparison.Ordinal);
        Assert.Contains("href=\"/people\">Cancel", await PageAsync(alex, "/people/new"), StringComparison.Ordinal);
    }

    /// <summary>The way back stays there while a town is looked for and chosen.</summary>
    [Fact]
    public async Task Choosing_a_town_from_setup_keeps_the_way_back()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Back to setup", await PageAsync(alex, "/weather/place?setup=true"), StringComparison.Ordinal);
        Assert.DoesNotContain("Back to setup", await PageAsync(alex, "/weather/place"), StringComparison.Ordinal);
        Assert.Contains("setup=true", (await PostAsync(alex, "/weather/place/town", ("town", "nowhere"), ("setup", "true"))).Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("/weather/place", (await PostAsync(alex, "/weather/place/stop")).Headers.Location!.ToString());
    }

    /// <summary>A home from before there was setup has chosen its apps and has its people: it's asked only where it is, if it hasn't said.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task A_phone_signed_up_in_setup_comes_back_to_setup(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        using var alex = await foyer.SignInAsync("alex");
        Assert.Contains("Until it’s set up", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        var phone = new[] { ("endpoint", "https://web.push.apple.com/" + Guid.NewGuid().ToString("N")), ("p256dh", Base64Url.EncodeToString([0x04, .. RandomNumberGenerator.GetBytes(64)])), ("auth", Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16))) };
        Assert.Equal("/setup/phone?done=on", (await PostAsync(alex, "/notifications/devices", [.. phone, ("setup", "true")])).Headers.Location!.ToString());
        Assert.Contains("You’ll be told", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        Assert.DoesNotContain("I don’t want any", await PageAsync(alex, "/setup/phone"), StringComparison.Ordinal);
        Assert.StartsWith("/setup/phone?done=test", (await PostAsync(alex, "/notifications/test", ("setup", "true"))).Headers.Location!.ToString(), StringComparison.Ordinal);
        // From the notifications page it goes back there, as it did.
        Assert.StartsWith("/notifications?done=test", (await PostAsync(alex, "/notifications/test", ("setup", "false"))).Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("/notifications?done=test", (await PostAsync(alex, "/notifications/test")).Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task How_it_looks_is_each_persons_own_and_a_childs_too()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var kid = await foyer.SignInAsync("child-juno");
        Assert.Equal("/setup/look?saved=1", (await PostAsync(kid, "/setup/look", ("clock", "24"), ("theme", "dark"))).Headers.Location!.ToString());
        Assert.Contains("data-theme=\"dark\"", await PageAsync(kid, "/setup/look"), StringComparison.Ordinal);
        Assert.DoesNotContain("data-theme=\"dark\"", await PageAsync(alex, "/setup/look"), StringComparison.Ordinal);
        Assert.Contains("12 hour clock", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        Assert.Contains("/setup/look?error=", (await PostAsync(kid, "/setup/look", ("clock", "13"), ("theme", "dark"))).Headers.Location!.ToString(), StringComparison.Ordinal);
        // The rest of setup isn't a child's, and nothing on these two pages sends them there.
        foreach (var path in new[] { "/setup/phone", "/setup/look" }) Assert.DoesNotContain("href=\"/setup\"", await PageAsync(kid, path), StringComparison.Ordinal);
        Assert.Contains("href=\"/setup/phone\"", await PageAsync(kid, "/"), StringComparison.Ordinal);
    }

    [Fact]
    [Setting("home.backups_asked")]
    public async Task Backups_are_asked_only_of_whoever_runs_it_and_again_in_a_while()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Foyer:RunBy=alex");
        using var alex = await foyer.SignInAsync("alex");
        using var robin = await foyer.SignInAsync("robin");
        using var api = await foyer.ApiAsync("parent");
        Assert.Contains("Without one, a lost disk", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        Assert.DoesNotContain("/setup/backups", await PageAsync(robin, "/setup"), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.OK, (await robin.GetAsync("/setup/backups", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PutAsJsonAsync("/v1/setup/steps/home.backups", new { state = "SETUP_STATE_DONE" }, Ct)).StatusCode);

        await PostAsync(alex, "/setup/step", ("id", "home.backups"), ("state", "Done"));
        Assert.Contains("alex says there are some", await PageAsync(alex, "/setup"), StringComparison.Ordinal);

        // Forty days on it still holds, as it does for a year; and doesn't once it's to be asked every thirty.
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var then = DateTimeOffset.UtcNow.AddDays(-40);
        await scope.ServiceProvider.GetRequiredService<HomeDbContext>().SetupSteps.Where(s => s.Id == "home.backups").ExecuteUpdateAsync(s => s.SetProperty(x => x.At, then), Ct);
        Assert.Contains("alex says there are some", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
        (await api.PutAsJsonAsync("/v1/settings/home.backups_asked", new { value = "30" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Contains("It’s a while since anyone said", await PageAsync(alex, "/setup"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_home_already_in_use_isnt_asked_what_it_has_answered()
    {
        await using var before = await Arrangement.StartAsync(services, split: false);
        using var alex = await before.SignInAsync("alex");
        await using var scope = before.Front.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>().AsTheOwner(before.Front.Services, HomeDbContext.Schema);
        var all = db.Database.GetMigrations().ToList();
        var at = all.FindIndex(m => m.EndsWith("_SetupSteps", StringComparison.Ordinal));
        await db.Database.MigrateAsync(all[at - 1], Ct);
        await ModuleDatabase.MigrateAsync<HomeDbContext>(before.Front.Services, Ct);
        using var api = await before.ApiAsync("parent");
        var setup = await SetupAsync(api);
        Assert.Equal(("2", "home.place"), (Said(setup, "done"), Said(setup, "next")));
        Assert.NotEqual("True", Said(setup, "isNew"));
        Assert.Contains(" checked", await PageAsync(alex, "/setup/apps"), StringComparison.Ordinal);

        // One line on Home and not the card, until either adult puts it away for both.
        Assert.Equal("True", Said(setup, "wasInUse"));
        using var robin = await before.SignInAsync("robin");
        foreach (var adult in new[] { alex, robin })
        {
            var page = await PageAsync(adult, "/");
            Assert.Contains("still to do in setup", page, StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"setup-next\"", page, StringComparison.Ordinal);
        }

        await PostAsync(alex, "/setup/shown", ("on", "false"));
        foreach (var adult in new[] { alex, robin }) Assert.DoesNotContain("still to do in setup", await PageAsync(adult, "/"), StringComparison.Ordinal);
    }
}
