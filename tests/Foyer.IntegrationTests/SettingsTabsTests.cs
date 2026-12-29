using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Chores;
using Foyer.StandIns;
using Foyer.Tests;

namespace Foyer.IntegrationTests;

/// <summary>Settings is several pages: every link to one of them, from anywhere, comes to what it's about.</summary>
public sealed partial class SettingsTabsTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    private static Task<Arrangement> StartAsync(Services services, bool split) =>
        Arrangement.StartAsync(services, split, ["alpha", "beta", "chores"], () => [new Alpha(), new Beta(), new ChoresPart()], null, "--Foyer:RunBy=alex");

    /// <summary>As a browser goes there: on to wherever it's sent, with what came after the #.</summary>
    private static async Task<(string At, string Page)> GoAsync(HttpClient browser, string to)
    {
        for (var hops = 0; hops < 5; hops++)
        {
            var answer = await browser.GetAsync(to.Split('#')[0], Ct);
            if (answer.Headers.Location is not { } next)
            {
                Assert.True(answer.StatusCode == HttpStatusCode.OK, $"{to} is {answer.StatusCode}");
                return (to, WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(Ct)));
            }

            to = next.IsAbsoluteUri ? next.PathAndQuery + next.Fragment : next.ToString();
        }

        throw new InvalidOperationException($"{to} goes round and round.");
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Every_link_into_settings_finds_what_its_for(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        using var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/settings/alpha.seats", new { value = "6" }, Ct)).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync("/v1/settings/chores.rota", new { value = "false" }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        foreach (var who in new[] { "alex", "sam", "child-robin" })
        {
            using var browser = await foyer.SignInAsync(who);
            var (toDo, seen) = (new Queue<string>(["/", "/settings", "/settings?q=a", "/settings?show=changed", "/settings/shared", "/settings/apps", "/calendar/calendars", "/notifications", "/lumen"]), new HashSet<string>());
            while (toDo.TryDequeue(out var from))
            {
                if (!seen.Add(from)) continue;
                if (who == "child-robin" && from == "/lumen") continue;
                var (at, page) = from == "/lumen" ? (from, WebUtility.HtmlDecode(await (await browser.GetAsync(from, Ct)).Content.ReadAsStringAsync(Ct))) : await GoAsync(browser, from);
                if (from.StartsWith("/settings", StringComparison.Ordinal) && at.Split('#') is [_, var id])
                {
                    Assert.True(page.Contains($"id=\"{Uri.UnescapeDataString(id)}\"", StringComparison.Ordinal), $"{who}: {from} comes to {at}, which hasn't got it");
                    Assert.DoesNotContain("any more", page);
                }

                foreach (Match link in Link().Matches(page)) toDo.Enqueue(link.Groups[1].Value);
            }

            Assert.Equal(who == "alex", seen.Any(s => s.StartsWith("/running", StringComparison.Ordinal)));
            Assert.Equal(who != "child-robin", seen.Any(s => s.StartsWith("/settings/apps/alpha", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task A_row_of_the_old_page_is_found_and_one_thats_gone_is_said_to_be()
    {
        await using var foyer = await StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        foreach (var (id, to) in new[] { ("alpha.seats", "/settings/apps/alpha"), ("part-beta", "/settings/apps"), ("home.week_starts", "/settings/shared"), ("yours-home.week_starts", "/settings"), ("chores.rota-1", "/settings/apps/chores") })
        {
            Assert.Equal($"{to}?at={id}#{id}", (await GoAsync(sam, "/settings/at/" + id)).At);
        }

        foreach (var id in new[] { "alpha.no_such", "gone", "home.log_level", "%3Cscript%3E" }) Assert.Contains("That setting isn’t here any more.", (await GoAsync(sam, "/settings/at/" + id)).Page);
        Assert.Equal("/running?at=home.log_level#home.log_level", (await GoAsync(alex, "/settings/at/home.log_level")).At);

        using var nobody = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = foyer.Address };
        var asked = await nobody.GetAsync("/settings/at/alpha.seats", Ct);
        Assert.Equal(HttpStatusCode.Redirect, asked.StatusCode);
        Assert.DoesNotContain("/settings/apps", asked.Headers.Location!.ToString().Split('?')[0]);
    }

    /// <summary>
    /// An app that isn't open to them, is off, or isn't installed: whatever answers about a setting says the same of one there is as of one there never was,
    /// but for what they typed themselves.
    /// </summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Nothing_says_what_an_app_has_to_whoever_it_isnt_open_to(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new Alpha(), new Beta(), new ChoresPart { Info = new ChoresPart().Info with { StartsClosed = true, Settings = [ChoresPart.Most with { AsksFirst = false }] } }], null, "--Home:FirstIn=alex");
        using var api = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        using var gran = await foyer.SignInAsync("gran");
        using var robin = await foyer.SignInAsync("child-robin");
        var me = (await api.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().First(p => p.GetProperty("name").GetString() == "alex").GetProperty("id").GetString()!;
        await PostAsync(alex, "/people/" + me, "/people/access", [("id", me), ("shown", "chores"), ("on", "chores")]);
        await Arrangement.SettleAsync();

        string[] theirs = [ChoresPart.Rota, ChoresPart.Rota + "-1", "chores.most", "chores.turn.on", "chores.turn.nothing"];
        // What's looked for, and what was changed: the same before anything of it was, and after.
        string[] lists = ["/settings", "/settings?show=changed", "/settings/changes", "/settings/shared", "/settings?q=rota", "/settings?q=most+jobs", "/settings?q=stars", "/settings/apps/chores"];
        var before = new Dictionary<(HttpClient, string), string>();
        foreach (var who in new[] { gran, robin }) foreach (var list in lists) before[(who, list)] = await ReadAsync(who, list);
        Assert.Contains("Saved.", await PostAsync(alex, "/settings/apps/chores", "/settings/value", [("id", "chores.most"), ("value", "5")]));
        await Arrangement.SettleAsync();
        Assert.Contains("Most jobs", await ReadAsync(alex, "/settings?show=changed"));
        foreach (var (asked, was) in before)
        {
            var (who, list) = asked;
            Assert.Equal(was, await ReadAsync(who, list));
            foreach (var name in new[] { "Most jobs", "Stars", ">Rota" }) Assert.DoesNotContain(name, was);
        }

        foreach (var who in new[] { gran, robin }) await SameAsync(who, theirs, "chores.nothing");
        // Off, for the one who was in it too.
        (await alex.GetAsync("/settings", Ct)).EnsureSuccessStatusCode();
        await PostAsync(alex, "/settings/apps", "/settings/part", [("id", "chores"), ("on", "false")]);
        await Arrangement.SettleAsync();
        foreach (var who in new[] { gran, robin }) await SameAsync(who, theirs, "chores.nothing");
        // Whoever's in it knows what it has, and may still choose for when it's on again.
        await SameAsync(alex, theirs, "chores.nothing", posts: false);
        Assert.DoesNotContain("Most jobs", await ReadAsync(alex, "/settings?q=most+jobs"));
        Assert.DoesNotContain("Most jobs", await ReadAsync(alex, "/settings?show=changed"));
        // And one this installation hasn't got is as one nobody ever made.
        string[] others = [.. new Beta().Info.Switches?.Select(s => s.Id) ?? [], .. new Beta().Info.Settings?.Select(s => s.Id) ?? [], "beta.anything"];
        foreach (var who in new[] { alex, gran, robin }) await SameAsync(who, others, "gone.nothing");

        async Task SameAsync(HttpClient who, string[] ids, string never, bool posts = true)
        {
            foreach (var id in ids)
            {
                foreach (var ask in new[] { "/settings/at/{0}", "/settings/apps/{1}?at={0}", "/settings/apps/{1}?saved={0}", "/settings/apps/{1}?at={0}&error=No&typed=9", "/settings?at=yours-{0}&error=No&typed=9", "/settings/shared?at={0}&error=No&typed=9", "/settings?at={0}", "/settings/shared?at={0}", "/settings/shared?saved={0}", "/settings?q={0}", "/settings?show=changed&at={0}" })
                {
                    Assert.Equal(await AskedAsync(who, ask, never), await AskedAsync(who, ask, id));
                }

                foreach (var to in posts ? ["/settings/value", "/settings/reset", "/settings/feature", "/settings/yours", "/settings/yours/reset"] : Array.Empty<string>())
                {
                    Assert.Equal((await PostAsync(who, "/settings", to, [("id", never), ("value", "false")])).Replace(never, "it", StringComparison.Ordinal), (await PostAsync(who, "/settings", to, [("id", id), ("value", "false")])).Replace(id, "it", StringComparison.Ordinal));
                }
            }
        }

        static async Task<string> AskedAsync(HttpClient who, string ask, string id)
        {
            var (at, page) = await GoAsync(who, string.Format(System.Globalization.CultureInfo.InvariantCulture, ask, id, id.Split('.')[0]));
            return at.Replace(id, "it", StringComparison.Ordinal) + Plain(page).Replace(id, "it", StringComparison.Ordinal);
        }

        static async Task<string> ReadAsync(HttpClient who, string path) => Plain((await GoAsync(who, path)).Page);

        static async Task<string> PostAsync(HttpClient who, string from, string to, (string, string)[] fields)
        {
            var token = Token().Match((await GoAsync(who, from)).Page).Groups[1].Value;
            var answer = await who.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
            if (answer.Headers.Location is not { } next) return $"{(int)answer.StatusCode}";
            var (at, page) = await GoAsync(who, next.ToString());
            return at + Plain(page);
        }

        // A form's token is another each time.
        static string Plain(string page) => Token().Replace(page, "");
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    /// <summary>To those who don't run Foyer its page answers as it did, and nothing on it or Settings says there is one.</summary>
    [Fact]
    public async Task Running_Foyer_is_beside_the_others_for_whoever_runs_it_alone()
    {
        await using var foyer = await StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        using var sam = await foyer.SignInAsync("sam");
        Assert.Contains("<a href=\"/running\" aria-current=\"page\">", await alex.GetStringAsync("/running", Ct));
        var refused = await sam.GetAsync("/running", Ct);
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
        Assert.DoesNotContain("subtabs", await refused.Content.ReadAsStringAsync(Ct));
        foreach (var path in new[] { "/settings", "/settings/shared", "/settings/apps", "/settings?q=log" }) Assert.DoesNotContain("Running Foyer", await sam.GetStringAsync(path, Ct));
        Assert.Contains("/running?at=home.log_level", WebUtility.HtmlDecode(await alex.GetStringAsync("/settings?q=log", Ct)));
    }

    /// <summary>Saved without a script: back on the same page, at the row, which says so.</summary>
    [Fact]
    public async Task Saving_stays_on_the_page()
    {
        await using var foyer = await StartAsync(services, split: false);
        using var alex = await foyer.SignInAsync("alex");
        foreach (var (to, fields, back) in new (string, (string, string)[], string)[]
        {
            ("/settings/value", [("id", "alpha.seats"), ("value", "6")], "/settings/apps/alpha?saved=alpha.seats#alpha.seats"),
            ("/settings/reset", [("id", "alpha.seats"), ("seen", "6")], "/settings/apps/alpha?saved=alpha.seats#alpha.seats"),
            ("/settings/value", [("id", "home.week_starts"), ("value", "Monday")], "/settings/shared?saved=home.week_starts#home.week_starts"),
            ("/settings/yours", [("id", "home.week_starts"), ("value", "Sunday")], "/settings?saved=yours-home.week_starts#yours-home.week_starts"),
            ("/settings/part", [("id", "beta"), ("on", "false"), ("who", "adults")], "/settings/apps?saved=part-beta#part-beta"),
        })
        {
            var answer = await ConnectionTests.PostAsync(alex, to, fields);
            Assert.Equal(back, answer.Headers.Location?.ToString());
            Assert.Contains("Saved.", (await GoAsync(alex, back)).Page);
        }

        var refused = await ConnectionTests.PostAsync(alex, "/settings/value", ("id", "alpha.seats"), ("value", "many"));
        Assert.Matches("^/settings/apps/alpha\\?at=alpha\\.seats&error=", refused.Headers.Location!.ToString());
        // It says which, and what it can be, and what was typed is there to put right.
        var (_, page) = await GoAsync(alex, refused.Headers.Location.ToString());
        Assert.Contains("“Seats” has to be a whole number, from ", page);
        Assert.Contains("value=\"many\"", page);
        // In its row, where the address goes without JavaScript too, and not at the top as well.
        Assert.EndsWith("#alpha.seats-wrong", refused.Headers.Location.ToString());
        Assert.Matches("id=\"alpha.seats-wrong\">“Seats”(?s:.*)aria-describedby=\"alpha.seats-wrong [^>]*aria-invalid=\"true\"", page);
        Assert.DoesNotContain("role=\"alert\"", page);
        // Whatever isn't on the page is said at the top.
        Assert.Contains("<p class=\"note wrong\" role=\"alert\" tabindex=\"-1\">No.</p>", (await GoAsync(alex, "/settings/apps/alpha?at=alpha.nothing&error=No.")).Page);

        // One's own.
        var own = (await ConnectionTests.PostAsync(alex, "/settings/yours", ("id", "home.week_starts"), ("value", "Noday"))).Headers.Location!.ToString();
        Assert.EndsWith("#yours-home.week_starts-wrong", own);
        Assert.Contains("id=\"yours-home.week_starts-wrong\">", (await GoAsync(alex, own)).Page);
    }

    [GeneratedRegex("href=\"((?:/settings|/running)(?:[/?#][^\"]*)?)\"")] private static partial Regex Link();
}
