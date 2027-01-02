using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Foyer.Host.Auth;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>The home in the sign-in, and switching (step 15, docs/design/homes-apart/switching.md).</summary>
public sealed partial class SwitchHomesTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    /// <summary>A Foyer with a second home, and Alex an adult in the first and a child in the second. Everyone else who signs in is in neither but by <paramref name="before"/>.</summary>
    private async Task<(Arrangement Foyer, Guid A, Guid B)> MadeAsync(bool split, params string[] before)
    {
        var foyer = await Arrangement.StartAsync(services, split);
        foreach (var name in (string[])["alex", .. before]) using (await foyer.SignInAsync(name)) { }
        var b = await SecondHome.BeginAsync(foyer, "The Shack", Ct);
        await SecondHome.AddAsync(foyer, "alex", b, adult: false, Ct);
        return (foyer, foyer.Home, b);
    }

    private static async Task<string> TokenAsync(HttpClient browser, string page = "/people") => Token().Match(await browser.GetStringAsync(page, Ct)) is { Success: true } found ? WebUtility.HtmlDecode(found.Groups[1].Value) : throw new InvalidOperationException("No form on " + page);

    private static Task<HttpResponseMessage> SwitchAsync(HttpClient browser, string token, Guid to) =>
        browser.PostAsync("/homes/switch", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("home", to.ToString())]), Ct);

    private static HttpRequestMessage Ask(HttpMethod how, string what, HttpContent? with = null, params (string Name, string Value)[] headers)
    {
        var ask = new HttpRequestMessage(how, what) { Content = with };
        foreach (var (name, value) in headers) ask.Headers.Add(name, value);
        return ask;
    }

    private static async Task<long> CountAsync(Arrangement foyer, string sql)
    {
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await using var ask = data.CreateCommand(sql);
        return (long)(await ask.ExecuteScalarAsync(Ct))!;
    }

    private static void IsOtherHome(HttpResponseMessage said)
    {
        Assert.Equal(HttpStatusCode.Conflict, said.StatusCode);
        Assert.True(said.Headers.Contains("X-Foyer-Other-Home"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_page_left_open_saves_nothing_in_the_other_home_and_keeps_what_was_typed(bool split)
    {
        var (foyer, a, b) = await MadeAsync(split);
        await using var _ = foyer;
        using var alex = await foyer.SignInAsync("alex");
        // Several, and none opened here before: they're asked, and see only their own.
        using (var first = await alex.GetAsync("/alpha/notes", Ct)) Assert.Equal("/homes?to=%2Falpha%2Fnotes", first.Headers.Location?.OriginalString);
        var choice = await alex.GetStringAsync("/homes", Ct);
        Assert.Contains("Which home?", choice);
        Assert.Contains("The Shack", choice);
        using (var chosen = await SwitchAsync(alex, Token().Match(choice).Groups[1].Value, a)) Assert.Equal(HttpStatusCode.Redirect, chosen.StatusCode);

        var tabA = await TokenAsync(alex, "/alpha/notes");
        using (await SwitchAsync(alex, tabA, b)) { }
        var page = "";
        const string Typed = "Soup & bread, \"warm\"\nfor two";
        foreach (var headers in new (string, string)[][] { [], [("Sec-Fetch-Mode", "navigate")], [("Sec-Fetch-Mode", "same-origin")] })
        {
            using var saved = await alex.SendAsync(Ask(HttpMethod.Post, "/alpha/notes/add", new FormUrlEncodedContent([new("__RequestVerificationToken", tabA), new("text", Typed)]), headers), Ct);
            IsOtherHome(saved);
            page = await saved.Content.ReadAsStringAsync(Ct);
            var said = WebUtility.HtmlDecode(page);
            Assert.Contains("You're in The Shack now", said);
            Assert.Contains("nothing was saved", said);
            Assert.Contains("Switch back to Home", said);
            Assert.Contains(Typed, said);
        }

        // By a script it's the same, in few words.
        using (var saved = await alex.SendAsync(Ask(HttpMethod.Post, "/alpha/notes/add", new FormUrlEncodedContent([new("__RequestVerificationToken", tabA), new("text", Typed)]), ("HX-Request", "true"), ("X-Foyer-Home", a.ToString())), Ct))
        {
            IsOtherHome(saved);
            Assert.Equal($"{{\"now\":{{\"id\":\"{b}\",\"name\":\"The Shack\"}},\"page\":{{\"id\":\"{a}\",\"name\":\"Home\"}}}}", await saved.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(0, await CountAsync(foyer, "SELECT count(*) FROM alpha.notes"));

        // Back, by the page's own button, and pressed again there: once.
        using var back = await alex.PostAsync("/homes/switch", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(page).Groups[1].Value), new("home", a.ToString()), new("then", "/alpha/notes/add"), new("to", "/alpha/notes"), new("kept.text", Typed)]), Ct);
        var again = await back.Content.ReadAsStringAsync(Ct);
        Assert.Contains("It isn't saved yet", WebUtility.HtmlDecode(again));
        Assert.Equal(0, await CountAsync(foyer, "SELECT count(*) FROM alpha.notes"));
        using (var saved = await alex.PostAsync("/alpha/notes/add", new FormUrlEncodedContent([new("__RequestVerificationToken", Token().Match(again).Groups[1].Value), new("text", Typed)]), Ct)) Assert.Equal("/alpha/notes", saved.Headers.Location?.OriginalString);
        Assert.Equal(1, await CountAsync(foyer, "SELECT count(*) FROM alpha.notes"));
    }

    /// <summary>Each address a form can be sent to, of Foyer's own and of every part, found in what's mapped and not from a list.</summary>
    [Fact]
    public async Task Every_posted_address_compares_the_home_in_the_forms_token()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, ["mise", "prospera", "potager", "tablinum", "feeding"],
            () => [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()], null,
            // So many at once is what this is.
            "--Limits:Person=100000");
        using (await foyer.SignInAsync("alex")) { }
        var b = await SecondHome.BeginAsync(foyer, "The Shack", Ct);
        await SecondHome.AddAsync(foyer, "alex", b, adult: true, Ct);
        using var alex = await foyer.SignInAsync("alex");
        using (await SwitchAsync(alex, await TokenAsync(alex, "/homes"), foyer.Home)) { }
        var token = await TokenAsync(alex);
        using (await SwitchAsync(alex, token, b)) { }

        var asked = 0;
        var wrong = new List<string>();
        foreach (var at in foyer.Servers[0].Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            if (at.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") != true || at.Metadata.GetMetadata<AnyHomeAttribute>() is not null) continue;
            var path = Filled(at.RoutePattern);
            // The API and hubs have no forms, and doors between containers take no session.
            if (path.Split('/') is var pieces && (pieces.Contains("v1") || pieces.Contains("hubs") || pieces[1] == "mcp" || pieces[1].StartsWith('_') || pieces.Any(p => p == "_parts") || path.Contains('.'))) continue;
            asked++;
            using var said = await alex.PostAsync(path, new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("words", "what was typed")]), Ct);
            if (said.StatusCode != HttpStatusCode.Conflict || !said.Headers.Contains("X-Foyer-Other-Home") || !(await said.Content.ReadAsStringAsync(Ct)).Contains("what was typed", StringComparison.Ordinal)) wrong.Add($"{at.RoutePattern.RawText} ({path}): {(int)said.StatusCode}");
        }

        Assert.True(wrong.Count == 0, $"Of {asked}, these don't say that another home is open, with what was typed:\n" + string.Join('\n', wrong.Distinct()));
        Assert.True(asked > 300, $"Only {asked} were found.");
    }

    private static string Filled(RoutePattern pattern) => "/" + string.Join('/', pattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
    {
        RoutePatternLiteralPart word => word.Content,
        RoutePatternSeparatorPart mark => mark.Content,
        RoutePatternParameterPart its => pattern.ParameterPolicies.TryGetValue(its.Name, out var rules) && rules.Select(r => r.Content).FirstOrDefault(c => c is not null) is { } rule
            ? rule switch { "guid" => "0199e000-0000-7000-8000-00000000000a", "int" or "long" => "7", "bool" => "true", "datetime" => "2027-01-01", _ when rule.Contains("(food|", StringComparison.Ordinal) => "food", _ => "7" } : "x",
        _ => "x",
    }))));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_page_asks_for_says_its_home_and_going_to_an_address_neednt(bool split)
    {
        var (foyer, a, b) = await MadeAsync(split);
        await using var _ = foyer;
        using var alex = await foyer.SignInAsync("alex");
        using (await SwitchAsync(alex, await TokenAsync(alex, "/homes"), a)) { }

        foreach (var (name, value) in new[] { ("HX-Request", "true"), ("X-Foyer-Live", "1"), ("Sec-Fetch-Mode", "cors") })
            foreach (var at in new[] { "/alpha/notes", "/people" })
            {
                using (var without = await alex.SendAsync(Ask(HttpMethod.Get, at, null, (name, value)), Ct)) IsOtherHome(without);
                using (var other = await alex.SendAsync(Ask(HttpMethod.Get, at, null, (name, value), ("X-Foyer-Home", b.ToString())), Ct)) IsOtherHome(other);
                using var same = await alex.SendAsync(Ask(HttpMethod.Get, at, null, (name, value), ("X-Foyer-Home", a.ToString())), Ct);
                Assert.Equal(HttpStatusCode.OK, same.StatusCode);
            }

        // A visit, straight or through the worker. What it says itself of a home changes nothing but that a wrong one is refused.
        foreach (var mode in new[] { "navigate", "same-origin" })
        {
            using var visit = await alex.SendAsync(Ask(HttpMethod.Get, $"/people?home={b}", null, ("Sec-Fetch-Mode", mode)), Ct);
            Assert.Equal(a.ToString(), visit.Headers.GetValues("X-Foyer-Home").Single());
        }

        using (var hub = await alex.PostAsync("/alpha/hubs/live/negotiate?negotiateVersion=1", null, Ct)) IsOtherHome(hub);
        using (var hub = await alex.PostAsync($"/alpha/hubs/live/negotiate?negotiateVersion=1&foyer-home={b}", null, Ct)) IsOtherHome(hub);
        // From a phone's queue, made in the other home.
        using (var kept = await alex.SendAsync(Ask(HttpMethod.Post, "/alpha/notes/add", new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(alex, "/alpha/notes")), new("text", "later")]),
            ("X-Foyer-Live", "1"), ("X-Foyer-Change", Guid.NewGuid().ToString()), ("X-Foyer-Home", b.ToString())), Ct)) IsOtherHome(kept);
        Assert.Equal(0, await CountAsync(foyer, "SELECT count(*) FROM alpha.notes"));
    }

    [Fact]
    public async Task Switching_ends_the_old_session_in_that_browser_alone()
    {
        var (foyer, a, b) = await MadeAsync(false);
        await using var _ = foyer;
        using var laptop = await foyer.SignInAsync("alex");
        using (await SwitchAsync(laptop, await TokenAsync(laptop, "/homes"), a)) { }
        using var phone = await foyer.SignInAsync("alex");
        var token = await TokenAsync(phone, "/homes");
        using (await SwitchAsync(phone, token, a)) { }

        var (jar, copy) = (((Arrangement.Cookies)Handler(phone)).All, foyer.NewBrowser());
        using var _1 = copy;
        ((Arrangement.Cookies)Handler(copy)).Take(jar);
        Assert.Equal(HttpStatusCode.OK, (await copy.GetAsync("/people", Ct)).StatusCode);
        var started = await CountAsync(foyer, "SELECT count(DISTINCT started_at) FROM home.kept_sign_ins");
        using (await SwitchAsync(phone, token, b)) { }
        // Who they are is as it was, with all the provider said: only the home is another.
        var format = foyer.Front.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme).TicketDataFormat;
        string[] Said(IReadOnlyDictionary<string, string> all) => [.. format.Unprotect(all[AuthSetup.SessionCookie])!.Principal.Claims.Select(c => $"{c.Type}={c.Value}").Order()];
        Assert.Equal(Said(jar), Said(((Arrangement.Cookies)Handler(phone)).All));
        Assert.StartsWith(b.ToString(), (await phone.GetAsync("/", Ct)).Headers.GetValues("X-Foyer-Home").Single(), StringComparison.Ordinal);
        // A copy of the old cookie is good for nothing, at once.
        Assert.Equal(HttpStatusCode.Redirect, (await copy.GetAsync("/people", Ct)).StatusCode);
        Assert.Equal(a.ToString(), (await laptop.GetAsync("/", Ct)).Headers.GetValues("X-Foyer-Home").Single());
        // It doesn't begin the days again.
        Assert.Equal((3, started), (await CountAsync(foyer, "SELECT count(*) FROM home.kept_sign_ins"), await CountAsync(foyer, "SELECT count(DISTINCT started_at) FROM home.kept_sign_ins")));
        // What was open last here opens next time.
        using (await phone.PostAsync("/signout", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct)) { }
        using var again = await foyer.SignInAsync("alex", on: phone);
        Assert.StartsWith(b.ToString(), (await again.GetAsync("/", Ct)).Headers.GetValues("X-Foyer-Home").Single(), StringComparison.Ordinal);
    }

    /// <summary>A page asked for with the old cookie, whose session is to be renewed, that takes until after the switch: its answer doesn't bring the old cookie back.</summary>
    [Fact]
    public async Task A_late_answer_leaves_the_new_home_open()
    {
        var part = new Dawdler();
        await using var foyer = await Arrangement.StartAsync(services, false, ["epsilon"], () => [part], null, "--Auth:AskedAgainAfter=00:00:02", "--Home:PartAnswer=5000");
        using (await foyer.SignInAsync("alex")) { }
        var b = await SecondHome.BeginAsync(foyer, "The Shack", Ct);
        await SecondHome.AddAsync(foyer, "alex", b, adult: false, Ct);
        using var alex = await foyer.SignInAsync("alex");
        var token = await TokenAsync(alex, "/homes");
        using (await SwitchAsync(alex, token, foyer.Home)) { }
        await Task.Delay(TimeSpan.FromSeconds(2.2), Ct);
        part.LookWait = TimeSpan.FromSeconds(4);
        var slow = alex.GetAsync("/", Ct);
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);
        using (await SwitchAsync(alex, token, b)) { }
        part.LookWait = TimeSpan.Zero;
        using var late = await slow;
        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.DoesNotContain(late.Headers.TryGetValues("Set-Cookie", out var set) ? set : [], c => c.StartsWith("foyer.session=", StringComparison.Ordinal));
        using var now = await alex.GetAsync("/people", Ct);
        Assert.StartsWith(b.ToString(), now.Headers.GetValues("X-Foyer-Home").Single(), StringComparison.Ordinal);
    }

    /// <summary>New to Foyer: with one home they belong in it, and with several they're nobody in any, as an adult and as a child.</summary>
    [Theory]
    [InlineData("sam", "parent")]
    [InlineData("child-robin", "child")]
    public async Task Somebody_new_arrives_where_theres_one_home_and_is_nobody_where_there_are_several(string who, string role)
    {
        await using (var alone = await Arrangement.StartAsync(services, false))
        {
            using var here = await alone.SignInAsync(who);
            Assert.Equal(HttpStatusCode.OK, (await here.GetAsync("/", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await here.GetAsync("/homes", Ct)).StatusCode);
            using var api = await alone.ApiAsync(role);
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/alpha/v1/meals", Ct)).StatusCode);
        }

        var (foyer, a, b) = await MadeAsync(false);
        await using var _ = foyer;
        using var stranger = await foyer.SignInAsync(who);
        foreach (var page in new[] { "/", "/people", "/who", "/alpha/notes", "/settings", "/search?q=a", "/calendar" })
        {
            using var said = await stranger.GetAsync(page, Ct);
            Assert.StartsWith("/homes?to=", said.Headers.Location?.OriginalString, StringComparison.Ordinal);
        }

        foreach (var page in new[] { "/homes", $"/homes/at?home={a}&to=/", "/denied", "/error/500" })
        {
            var said = await (await stranger.GetAsync(page, Ct)).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("Alex", said);
            Assert.DoesNotContain("The Shack", said);
        }

        Assert.Contains("There's no home here for you", WebUtility.HtmlDecode(await stranger.GetStringAsync("/homes", Ct)));
        using (await SwitchAsync(stranger, await TokenAsync(stranger, "/homes"), b)) { }
        Assert.StartsWith("/homes", (await stranger.GetAsync("/people", Ct)).Headers.Location?.OriginalString, StringComparison.Ordinal);
        using var token = await foyer.ApiAsync(role);
        Assert.Equal(HttpStatusCode.Forbidden, (await token.GetAsync("/alpha/v1/meals", Ct)).StatusCode);
        Assert.Equal(1, await CountAsync(foyer, $"SELECT count(*) FROM home.people WHERE household_id = '{a}'"));
    }

    [Fact]
    public async Task Somebody_in_one_home_is_told_of_no_other_and_one_put_out_chooses_among_the_rest()
    {
        var (foyer, a, b) = await MadeAsync(false, "sam");
        await using var _ = foyer;
        using (var sam = await foyer.SignInAsync("sam"))
        {
            var page = await sam.GetStringAsync("/", Ct);
            Assert.DoesNotContain("Switch home", page);
            Assert.DoesNotContain("The Shack", page);
            Assert.Equal("/", (await sam.GetAsync("/homes", Ct)).Headers.Location?.OriginalString);
        }

        using var alex = await foyer.SignInAsync("alex");
        using (await SwitchAsync(alex, await TokenAsync(alex, "/homes"), b)) { }
        var shown = await alex.GetStringAsync("/", Ct);
        Assert.Contains("Switch home", shown);
        Assert.Contains("The Shack", shown);
        var asks = WebUtility.HtmlDecode(await alex.GetStringAsync($"/homes/at?home={a}&to=/people/secret", Ct));
        Assert.Contains("This is in Home", asks);

        await CountAsync(foyer, $"WITH over AS (UPDATE home.memberships SET ends_on = '2020-01-01' WHERE household_id = '{b}' RETURNING 1) SELECT count(*) FROM over");
        SecondHome.Tell(foyer, b);
        using (var out_ = await alex.GetAsync("/people", Ct)) Assert.StartsWith("/homes?to=", out_.Headers.Location?.OriginalString, StringComparison.Ordinal);
        Assert.DoesNotContain("The Shack", await alex.GetStringAsync("/homes", Ct));
    }

    /// <summary>A token that names no home is for its account's only one, and of several none is guessed.</summary>
    [Fact]
    public async Task A_token_is_for_its_accounts_only_home_or_the_one_it_names()
    {
        await using var foyer = await Arrangement.StartAsync(services, false);
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/v1/people", Ct)).StatusCode);
        var b = await SecondHome.BeginAsync(foyer, "The Shack", Ct);
        var who = new JsonWebToken(api.DefaultRequestHeaders.Authorization!.Parameter);
        await SecondHome.AddAsync(foyer, who.Issuer, who.Subject, null, b, adult: true, Ct);
        // Of that home, and not of the first, where nobody has such an account.
        Assert.Contains("Lex", await api.GetStringAsync("/v1/people", Ct));
        await SecondHome.AddAsync(foyer, who.Issuer, who.Subject, null, foyer.Home, adult: true, Ct);

        using var said = await api.GetAsync("/v1/people", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, said.StatusCode);
        Assert.Contains("more than one home", await said.Content.ReadAsStringAsync(Ct));

        // One that names a home is for that, whatever the request says itself, and needs to be in it.
        foreach (var (home, page) in new[] { (foyer.Home, b), (b, foyer.Home) })
        {
            using var named = await foyer.ApiInAsync(home.ToString());
            using var ask = Ask(HttpMethod.Get, $"/v1/people?home={page}&foyer-home={page}", null, ("X-Foyer-Home", page.ToString()));
            using var people = await named.SendAsync(ask, Ct);
            Assert.Equal(HttpStatusCode.OK, people.StatusCode);
            var id = JsonNode.Parse(await people.Content.ReadAsStringAsync(Ct))!["people"]!.AsArray().Select(p => (string)p!["id"]!).ToList();
            Assert.Equal(1, await CountAsync(foyer, $"SELECT count(DISTINCT household_id) FROM home.people WHERE id = ANY('{{{string.Join(',', id)}}}') AND household_id = '{home}'"));
            Assert.Equal(0, await CountAsync(foyer, $"SELECT count(*) FROM home.people WHERE id = ANY('{{{string.Join(',', id)}}}') AND household_id <> '{home}'"));
        }

        await CountAsync(foyer, $"WITH over AS (UPDATE home.memberships SET ends_on = '2020-01-01' WHERE household_id = '{b}' RETURNING 1) SELECT count(*) FROM over");
        SecondHome.Tell(foyer, b);
        foreach (var home in new[] { b.ToString(), Guid.NewGuid().ToString(), "the shack" })
        {
            using var named = await foyer.ApiInAsync(home);
            using var no = await named.GetAsync("/v1/people", Ct);
            Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode);
            Assert.DoesNotContain("The Shack", await no.Content.ReadAsStringAsync(Ct));
        }
    }

    private static HttpMessageHandler Handler(HttpClient client) =>
        (HttpMessageHandler)typeof(HttpMessageInvoker).GetField("_handler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(client)!;
}
