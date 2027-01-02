using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.IntegrationTests;

/// <summary>Who gets in, what a failure says, and what happens at the awkward moments. The same in both arrangements.</summary>
public partial class BoundaryTests(Services services)
{
    public static TheoryData<bool> Both => [false, true];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient who, string page, string to, params (string, string)[] fields)
    {
        var token = TokenField().Match(await who.GetStringAsync(page, Ct)).Groups[1].Value;
        return await who.PostAsync(to, new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
    }

    /// <summary>What's between containers isn't there for anyone else, signed in or not. Refused on the front before who's asking or any part comes into it.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Addresses_between_containers_arent_there_for_anyone_else(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        static List<string> Inside(IEndpointRouteBuilder app) =>
            [.. app.DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Select(e => "/" + e.RoutePattern.RawText?.TrimStart('/')).Where(p => p.StartsWith("/_", StringComparison.Ordinal)).Distinct().Except(["/_framework/opaque-redirect"]).Order(StringComparer.Ordinal)];
        // All there are, but for one Blazor adds for its script, which no page here has: that's refused too. Another needs a proof of its own, and a line in Pipeline.IsInside.
        Assert.Equal(["/_models/ask", "/_models/show", "/_models/state"], Inside(foyer.Front));
        Assert.Equal(split ? ["/_about-people/alpha", "/_part-copies/alpha", "/_part-deletes/alpha/go", "/_part-deletes/alpha/look"] : ["/_models/ask", "/_models/show", "/_models/state"], Inside(foyer.Of("alpha")));

        using var app = await foyer.ApiAsync("parent");
        foreach (var who in new[] { foyer.NewBrowser(), await foyer.SignInAsync("alex"), app })
        {
            foreach (var path in new[] { "/_models/ask", "/_models/state", "/_models/show", "/_about-people/alpha", "/_about-people/beta", "/_part-copies/alpha", "/_part-deletes/alpha/go", "/_part-deletes/alpha/look", "/_PART-deletes/alpha/go", "/_ABOUT-people/alpha", "/%5Fabout-people/alpha", "/_framework/opaque-redirect", "/_parts/card", "/_assets/alpha.css", "/_anything", "/_" })
            {
                Assert.Equal((path, HttpStatusCode.NotFound), (path, (await who.PostAsJsonAsync(path, new { What = 1 }, Ct)).StatusCode));
                // Only posted to, so another way of asking for the front's own doors is a page there isn't, and signing in comes first.
                if (!path.StartsWith("/_models/", StringComparison.Ordinal)) Assert.Equal((path, HttpStatusCode.NotFound), (path, (await who.GetAsync(path, Ct)).StatusCode));
            }
        }

        if (!split) return;
        // Nor at a part's own container, for whoever gets that far without the front's proof, even for the right home.
        using var near = new HttpClient { BaseAddress = new Uri(foyer.Of("alpha").Urls.First()) };
        using var _ = foyer.InItsHome();
        foreach (var path in Inside(foyer.Of("alpha")))
        {
            foreach (var proof in new[] { null, "made up", foyer.Front.Services.GetRequiredService<FrontProof>().Make("/_about-people/beta", []) })
            {
                using var ask = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent([]) };
                ask.Headers.Add(OwnCall.Header, foyer.Front.Services.GetRequiredService<OwnCall>().Word());
                if (proof is not null) ask.Headers.Add(FrontProof.Header, proof);
                Assert.Equal((path, HttpStatusCode.NotFound), (path, (await near.SendAsync(ask, Ct)).StatusCode));
            }
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Without_signing_in_only_public_things_answer(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var stranger = foyer.NewBrowser();
        foreach (var path in new[] { "/", "/people", "/settings", "/alpha/plan", "/alpha/notes", "/beta/week", "/beta/admin", "/alpha/_parts/card", "/attention/count", "/nothing" })
        {
            var r = await stranger.GetAsync(path, Ct);
            Assert.True(r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.AbsoluteUri.StartsWith(new Uri(foyer.Address, "/").Scheme) && r.Headers.Location.AbsolutePath.EndsWith("/authorize"), $"{path}: {r.StatusCode}");
        }

        foreach (var path in new[] { "/v1/people", "/v1/parts", "/alpha/v1/meals", "/beta/v1/costs" }) Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(path, Ct)).StatusCode);
        foreach (var path in new[] { "/health/live", "/health/ready", "/manifest.webmanifest", "/apple-touch-icon.png", "/_foyer/css/foyer.css", "/alpha/_assets/alpha.css" })
        {
            Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync(path, Ct)).StatusCode);
        }

        // Signed in at the provider, but with no role in this household.
        Assert.Contains("/denied", (await (await foyer.SignInAsync("norole-x")).GetAsync("/", Ct)).Headers.Location!.OriginalString);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_child_cant_reach_an_adults_part_or_change_anything_of_foyers(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var child = await foyer.ApiAsync("child");
        Assert.Equal(HttpStatusCode.NotFound, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/alpha/v1/meals", Ct)).StatusCode);
        Assert.DoesNotContain("beta", await child.GetStringAsync("/v1/parts", Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PutAsJsonAsync("/v1/parts/beta", new { on = true, adultsOnly = false }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await child.PostAsJsonAsync("/v1/people", new { name = "X", role = 1 }, Ct)).StatusCode);

        // Opened to everyone, it's theirs too.
        (await (await foyer.ApiAsync("parent")).PutAsJsonAsync("/v1/parts/beta", new { on = true, adultsOnly = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await child.GetAsync("/beta/v1/costs", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_form_left_open_while_its_part_goes_off_changes_nothing(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(alex, "/alpha/notes", "/alpha/notes/add", ("text", "first"))).StatusCode);

        var token = TokenField().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        var api = await foyer.ApiAsync("parent");
        (await api.PutAsJsonAsync("/v1/parts/alpha", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var late = await alex.PostAsync("/alpha/notes/add", new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("text", "late")]), Ct);
        Assert.Equal(HttpStatusCode.NotFound, late.StatusCode);

        (await api.PutAsJsonAsync("/v1/parts/alpha", new { on = true }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        var notes = await alex.GetStringAsync("/alpha/notes", Ct);
        Assert.Contains("first", notes);
        Assert.DoesNotContain("late", notes);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_link_that_hangs_costs_the_page_a_second_at_most(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, "--Alpha:Slow=30", "--Home:PartAnswer=1000");
        var alex = await foyer.SignInAsync("alex");
        await alex.GetStringAsync("/alpha/notes", Ct); // the first page also warms things up
        var took = Stopwatch.StartNew();
        var plan = await alex.GetStringAsync("/alpha/plan", Ct);
        Assert.True(took.Elapsed < TimeSpan.FromSeconds(2.5), $"It took {took.Elapsed}");
        Assert.Contains("Roast chicken", plan);
        Assert.Contains("Beta isn&#x27;t available just now", plan);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_failure_is_a_page_that_says_nothing_of_it(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        var r = await alex.GetAsync("/alpha/fails", Ct);
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        Assert.Contains("Something went wrong", text);
        Assert.Contains("id=\"app\"", text);
        Assert.DoesNotContain("secret detail", text);
        Assert.DoesNotContain("InvalidOperation", text);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_the_api_refuses_a_page_is_said_on_a_page(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        foreach (var (status, words) in new[] { (HttpStatusCode.Forbidden, "isn't yours to change"), (HttpStatusCode.NotFound, "There's nothing here") })
        {
            var r = await alex.GetAsync($"/alpha/refused/{(int)status}", Ct);
            var text = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(Ct));
            Assert.Equal(status, r.StatusCode);
            Assert.Contains(words, text);
            Assert.Contains("id=\"app\"", text);
        }
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_expired_session_sends_a_swapped_page_to_sign_in(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var stranger = foyer.NewBrowser();
        stranger.DefaultRequestHeaders.Add("HX-Request", "true");
        stranger.DefaultRequestHeaders.Add("HX-Boosted", "true");
        var r = await stranger.GetAsync("/alpha/plan?week=2", Ct);
        Assert.Equal("/alpha/plan?week=2", Assert.Single(r.Headers.GetValues("HX-Redirect")));
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Every_answer_has_our_headers_and_files_are_kept_by_what_they_hold(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        foreach (var path in new[] { "/", "/alpha/plan", "/nothing", "/alpha/fails", "/alpha/_assets/alpha.css" })
        {
            var r = await alex.GetAsync(path, Ct);
            Assert.Contains("frame-ancestors 'none'", Assert.Single(r.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("nosniff", Assert.Single(r.Headers.GetValues("X-Content-Type-Options")));
            Assert.Single(r.Headers.GetValues("X-Foyer"));
            if (!path.Contains("_assets")) Assert.True(r.Headers.CacheControl!.NoStore, path);
        }

        var page = await alex.GetStringAsync("/alpha/plan", Ct);
        foreach (Match asset in Regex.Matches(page, "(?:href|src)=\"(/[^\"]*(?:_foyer|_assets)/[^\"]*\\?v=[^\"]*)\""))
        {
            var r = await alex.GetAsync(asset.Groups[1].Value, Ct);
            Assert.True(r.IsSuccessStatusCode && r.Headers.CacheControl!.MaxAge > TimeSpan.FromDays(300), asset.Value);
        }

        Assert.Contains("/alpha/_assets/alpha.css", page);
        Assert.DoesNotContain("<script>", page);
    }

    [Fact]
    public void Pages_have_only_the_api()
    {
        Assert.Empty(ApiOnly.Offenders(typeof(Foyer.Host.FoyerApp).Assembly));
        Assert.Empty(ApiOnly.Offenders(typeof(Foyer.StandIns.Alpha).Assembly));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_app_with_only_a_token_gets_what_the_pages_show(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        async Task<JsonElement> Get(HttpClient who, string path) => JsonDocument.Parse(await who.GetStringAsync(path, Ct)).RootElement;
        var (adult, child) = (await foyer.ApiAsync("parent"), await foyer.ApiAsync("child"));
        async Task<JsonElement> Search(string q) => await (await child.PostAsJsonAsync("/v1/search", new { q }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.True((await Get(adult, "/v1/me")).GetProperty("isAdult").GetBoolean());
        Assert.False((await Get(child, "/v1/me")).GetProperty("isAdult").GetBoolean());
        var bill = Assert.Single((await Get(adult, "/v1/attention")).GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(("beta", "Home insurance is due"), (bill.GetProperty("part").GetString(), bill.GetProperty("title").GetString()));
        Assert.Empty((await Get(child, "/v1/attention")).GetProperty("items").EnumerateArray());
        Assert.Equal("Roast chicken", Assert.Single((await Search("chicken")).GetProperty("hits").EnumerateArray().ToList()).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await child.PostAsJsonAsync("/v1/search", new { q = "" }, Ct)).StatusCode);
        Assert.Equal(["alpha", "beta"], (await Get(adult, "/v1/parts")).GetProperty("parts").EnumerateArray().Select(p => p.GetProperty("id").GetString()));

        if (!split) return;
        await foyer.StopOneAsync("beta");
        Assert.Equal("beta", Assert.Single((await Get(adult, "/v1/attention")).GetProperty("unavailableParts").EnumerateArray().ToList()).GetString());
        Assert.DoesNotContain("beta", await child.GetStringAsync("/v1/attention", Ct));
    }

    [Fact]
    public async Task People_api_and_the_sign_in_that_says_who_it_is()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var api = await foyer.ApiAsync("parent");
        async Task<JsonElement> Read(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(Ct)).RootElement;

        var sam = await Read(await api.PostAsJsonAsync("/v1/people", new { name = " Sam ", role = "HOUSEHOLD_ROLE_ADULT" }, Ct));
        Assert.Equal("Sam", sam.GetProperty("name").GetString());
        Assert.False(sam.GetProperty("hasSignIn").GetBoolean());
        var again = await api.PostAsJsonAsync("/v1/people", new { name = "SAM", role = "HOUSEHOLD_ROLE_CHILD" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Contains("already someone called SAM", await again.Content.ReadAsStringAsync(Ct));
        var bad = await (await api.PostAsJsonAsync("/v1/people", new { name = "" }, Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("Enter a name.", bad);
        Assert.Contains("Choose adult or child.", bad);

        // A sign-in that isn't known says who it is, whatever its name; with nobody left it could be, the next is a new person.
        var me = await foyer.SignInAsync("sam");
        Assert.StartsWith("/who", (await me.GetAsync("/", Ct)).Headers.Location!.OriginalString);
        await PostAsync(me, "/who", "/who", ("person", sam.GetProperty("id").GetString()!), ("to", "/"));
        Assert.Contains("aria-label=\"Sam: your menu\"", await me.GetStringAsync("/", Ct));
        var other = await foyer.SignInAsync("sam jones");
        Assert.Contains("aria-label=\"sam 2: your menu\"", await other.GetStringAsync("/", Ct));
        var list = (await Read(await api.GetAsync("/v1/people", Ct))).GetProperty("people").EnumerateArray().ToList();
        // "Test" is the app that added Sam.
        Assert.Equal(["Test", "Sam", "sam 2"], list.Select(p => p.GetProperty("name").GetString()));
        Assert.All(list, p => Assert.True(p.GetProperty("hasSignIn").GetBoolean()));

        // Until another adult says it's Sam, they can change nobody.
        var id = sam.GetProperty("id").GetString()!;
        Assert.Equal(HttpStatusCode.Redirect, (await me.GetAsync("/people/new", Ct)).StatusCode);
        (await api.PostAsJsonAsync($"/v1/people/{id}/sign-in:confirm", new { }, Ct)).EnsureSuccessStatusCode();

        // On the pages: a mistake is shown on the form, a good one saved, and nobody removes themselves.
        var wrong = await PostAsync(me, "/people/new", "/people/new", ("_handler", "person"), ("Form.Name", "Sam"), ("Form.Role", "1"), ("Form.Colour", "2"));
        Assert.Contains("already someone called Sam", await wrong.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(me, "/people/new", "/people/new", ("_handler", "person"), ("Form.Name", "Robin"), ("Form.Role", "2"), ("Form.Colour", "3"))).StatusCode);
        Assert.Contains("Robin", await me.GetStringAsync("/people", Ct));
        Assert.DoesNotContain("Remove Sam", await me.GetStringAsync($"/people/{id}", Ct));
        await PostAsync(me, "/people", "/people/remove", ("id", id));
        Assert.Contains(id, await api.GetStringAsync("/v1/people", Ct));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Not_kept_a_session_ends_when_the_sign_in_does_however_busy(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split, null, $"--Auth:Authority={services.ShortIssuer}", "--Home:SignedInIdle=0");
        var alex = await foyer.SignInAsync("alex");
        var busy = Stopwatch.StartNew();
        while (busy.Elapsed < TimeSpan.FromSeconds(9.5))
        {
            await alex.GetAsync("/attention", Ct);
            await Task.Delay(500, Ct);
        }

        Assert.EndsWith("/authorize", (await alex.GetAsync("/attention", Ct)).Headers.Location!.AbsolutePath);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Signing_in_comes_back_to_a_page_of_ours(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var stranger = foyer.NewBrowser();
        foreach (var path in new[] { "//evil.example/x", "/%5Cevil.example/x" })
        {
            var r = await stranger.GetAsync(new Uri(foyer.Address.GetLeftPart(UriPartial.Authority) + path), Ct);
            Assert.True(r.StatusCode == HttpStatusCode.NotFound || !r.Headers.Location!.OriginalString.Contains("evil", StringComparison.Ordinal), $"{path}: {r.StatusCode} {r.Headers.Location}");
        }

        // The bell, or a form, that finds the session over: back to the page it's on.
        async Task<string> BackFrom(HttpMethod method, string path, params (string, string)[] headers)
        {
            var request = new HttpRequestMessage(method, path) { Headers = { { "HX-Request", "true" } } };
            foreach (var (name, value) in headers) request.Headers.Add(name, value);
            return Assert.Single((await stranger.SendAsync(request, Ct)).Headers.GetValues("HX-Redirect"));
        }

        var plan = new Uri(foyer.Address, "/alpha/plan?week=2").AbsoluteUri;
        Assert.Equal("/alpha/plan?week=2", await BackFrom(HttpMethod.Get, "/attention/count", ("HX-Current-URL", plan)));
        Assert.Equal("/alpha/plan?week=2&unsaved=1", await BackFrom(HttpMethod.Post, "/alpha/notes/add", ("Referer", plan)));
        Assert.Equal("/alpha/plan?week=2", await BackFrom(HttpMethod.Post, "/theme", ("Referer", plan)));
        Assert.Equal("/alpha/plan?week=2", await BackFrom(HttpMethod.Post, "/alpha/notes/add", ("Referer", plan), ("X-Foyer-Change", Guid.NewGuid().ToString())));
        Assert.Equal("/?unsaved=1", await BackFrom(HttpMethod.Post, "/alpha/notes/add", ("Referer", "https://evil.example/x")));
        Assert.Equal("/alpha/notes", await BackFrom(HttpMethod.Get, "/alpha/notes", ("HX-Boosted", "true"), ("HX-Current-URL", plan)));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Someone_let_in_nowhere_gets_one_plain_page(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        // Refused by the provider: told so, not sent round again.
        var stranger = foyer.NewBrowser();
        var state = System.Web.HttpUtility.ParseQueryString((await stranger.GetAsync("/", Ct)).Headers.Location!.Query)["state"];
        var refused = await stranger.GetAsync("/signin-oidc?error=access_denied&state=" + Uri.EscapeDataString(state!), Ct);
        Assert.Equal("/denied", refused.Headers.Location!.OriginalString);
        var broken = await foyer.NewBrowser().GetAsync("/signin-oidc", Ct);
        Assert.Equal("/", broken.Headers.Location!.OriginalString);

        // Signed in with no role: no bell to fetch this very page into itself, and a way to sign out.
        var nobody = await foyer.SignInAsync("norole-x");
        var page = await nobody.GetStringAsync("/denied", Ct);
        Assert.DoesNotContain("/attention/count", page);
        Assert.DoesNotContain("href=\"/people\"", page);
        Assert.Contains("action=\"/signout\"", page);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync("/attention/count", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task The_api_takes_a_token_only_however_its_address_is_written(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        foreach (var path in new[] { "/v1/people", "/V1/people", "/alpha/V1/meals" }) Assert.Equal(HttpStatusCode.Unauthorized, (await alex.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await alex.PostAsJsonAsync("/V1/people", new { name = "X", role = 1 }, Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_adults_page_in_a_hidden_part_is_no_page_at_all(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        Assert.Equal(HttpStatusCode.OK, (await (await foyer.SignInAsync("alex")).GetAsync("/beta/admin", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await foyer.SignInAsync("child-robin")).GetAsync("/beta/admin", Ct)).StatusCode);
    }

    [Fact]
    public async Task Opening_a_part_to_children_is_always_said()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var api = await foyer.ApiAsync("parent");
        var beta = JsonDocument.Parse(await (await api.PutAsJsonAsync("/v1/parts/beta", new { on = true }, Ct)).Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.True(beta.GetProperty("adultsOnly").GetBoolean());
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(await foyer.SignInAsync("alex"), "/settings", "/settings/part", ("id", "beta"), ("on", "true"))).StatusCode);
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await (await foyer.ApiAsync("child")).GetAsync("/beta/v1/costs", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task While_the_database_is_out_pages_say_so_and_quickly(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        await alex.GetStringAsync("/alpha/plan", Ct);
        await using var admin = new NpgsqlConnection(foyer.Database);
        await admin.OpenAsync(Ct);
        await using (var hold = new NpgsqlCommand("BEGIN; LOCK TABLE home.parts, home.people IN ACCESS EXCLUSIVE MODE", admin)) await hold.ExecuteNonQueryAsync(Ct);

        // Answers late: what was last known does for a while, and nobody queues.
        var took = Stopwatch.StartNew();
        foreach (var r in await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => alex.GetAsync("/alpha/plan", Ct)))) Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True(took.Elapsed < TimeSpan.FromSeconds(12), $"It took {took.Elapsed}");
        await using (var free = new NpgsqlCommand("ROLLBACK; ALTER TABLE home.parts RENAME TO gone", admin)) await free.ExecuteNonQueryAsync(Ct);
        try
        {
            // Not known at all, in a server that has just come up: a page of ours, whole.
            var store = new Foyer.Host.Parts.PartsStore(foyer.Front.Services.GetRequiredService<IServiceScopeFactory>(), foyer.Front.Services.GetRequiredService<Foyer.Host.Parts.ModuleSet>(),
                foyer.Front.Services.GetRequiredService<Foyer.Host.Infrastructure.Assets>(), foyer.Front.Services.GetRequiredService<ISettings>(), TimeProvider.System);
            await Assert.ThrowsAsync<Foyer.Host.Parts.PartsUnknownException>(() => store.AllAsync(Ct));
        }
        finally
        {
            await using var back = new NpgsqlCommand("ALTER TABLE home.gone RENAME TO parts", admin);
            await back.ExecuteNonQueryAsync(Ct);
        }
    }

    [Fact]
    public async Task Containers_starting_together_share_one_key_and_people_signing_in_together_are_two()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        Assert.Single(Directory.GetFiles(foyer.Keys, "key-*.xml"));
        await Task.WhenAll(foyer.SignInAsync("sam"), foyer.SignInAsync("sam jones"), foyer.SignInAsync("sam"));
        var people = JsonDocument.Parse(await (await foyer.ApiAsync("parent")).GetStringAsync("/v1/people", Ct)).RootElement.GetProperty("people").EnumerateArray().ToList();
        Assert.Equal(2, people.Count);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task A_cards_form_works_on_the_first_page_someone_opens(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        var card = Regex.Match(await alex.GetStringAsync("/", Ct), "action=\"/alpha/notes/add\".*?</form>", RegexOptions.Singleline).Value;
        var saved = await alex.PostAsync("/alpha/notes/add", new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", TokenField().Match(card).Groups[1].Value), KeyValuePair.Create("text", "from the card")]), Ct);
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
    }

    [Fact]
    public async Task An_older_containers_word_never_replaces_a_newer_ones()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var here = foyer.Front.Services;
        Foyer.Host.Parts.PartsStore New() => new(here.GetRequiredService<IServiceScopeFactory>(), here.GetRequiredService<Foyer.Host.Parts.ModuleSet>(), here.GetRequiredService<Foyer.Host.Infrastructure.Assets>(), here.GetRequiredService<ISettings>(), TimeProvider.System);
        var (older, newer) = (New(), New());
        await older.BeatAsync(Ct);
        await newer.BeatAsync(Ct);
        await older.BeatAsync(Ct);
        await older.StopAsync(Ct);
        Assert.NotNull((await New().AllAsync(Ct))["alpha"].SeenAt);
    }

    [Fact]
    public async Task Every_v1_route_of_foyers_own_comes_from_a_proto()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, parts: []);
        var routes = foyer.Front.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("v1/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(routes);
        Assert.All(routes, r => Assert.NotNull(r.Metadata.GetMetadata<Grpc.AspNetCore.Server.GrpcMethodMetadata>()));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Answers_are_compressed_only_for_foyer_itself(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        async Task<string> Encoding(string path, string? from)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "br");
            if (from is not null) request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", from);
            using var answer = await alex.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return string.Join(',', answer.Content.Headers.ContentEncoding);
        }

        foreach (var page in new[] { "/", "/alpha/plan", "/beta/week" })
        {
            Assert.Equal("br", await Encoding(page, "same-origin"));
            Assert.Equal("", await Encoding(page, "cross-site"));
            Assert.Equal("", await Encoding(page, null));
        }

        Assert.Equal("br", await Encoding("/_foyer/css/foyer.css", null));
    }

    [Fact]
    public async Task It_installs_and_works_offline_with_files_that_exist()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true);
        using var anyone = new HttpClient { BaseAddress = foyer.Address };
        var manifest = await anyone.GetFromJsonAsync<JsonElement>("/manifest.webmanifest", Ct);
        Assert.Equal("Foyer", manifest.GetProperty("name").GetString());
        // A link goes to the window that's open, and never navigates it by itself: something could be half typed there (js/foyer.js asks).
        Assert.Equal(["focus-existing", "auto"], manifest.GetProperty("launch_handler").GetProperty("client_mode").EnumerateArray().Select(m => m.GetString()));
        foreach (var icon in manifest.GetProperty("icons").EnumerateArray())
            Assert.Equal("image/png", (await anyone.GetAsync(icon.GetProperty("src").GetString(), Ct)).Content.Headers.ContentType?.MediaType);

        using var worker = await anyone.GetAsync("/sw.js", Ct);
        Assert.Equal("no-cache", worker.Headers.CacheControl?.ToString());
        var script = await worker.Content.ReadAsStringAsync(Ct);
        Assert.Contains(worker.Headers.GetValues("X-Foyer").Single(), script, StringComparison.Ordinal);
        Assert.DoesNotMatch("__[A-Z]+__", script);
        var files = KeptFile().Matches(script).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("/_foyer/offline.html", files);
        foreach (var file in files) Assert.Equal(HttpStatusCode.OK, (await anyone.GetAsync(file, Ct)).StatusCode);

        // Every script and style a page asks for is among them.
        var page = await (await foyer.SignInAsync("alex")).GetStringAsync("/", Ct);
        foreach (Match asked in PageFile().Matches(page)) Assert.Contains(asked.Groups[1].Value, files);
    }

    /// <summary>Held down, the installed app's icon offers a part's pages while the part is on. The browser asks for them without saying who for.</summary>
    [Fact]
    public async Task Its_icon_offers_the_pages_of_parts_that_are_on()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var anyone = new HttpClient { BaseAddress = foyer.Address };
        async Task<string[]> OffersAsync() => (await anyone.GetFromJsonAsync<JsonElement>("/manifest.webmanifest", Ct)).TryGetProperty("shortcuts", out var all)
            ? [.. all.EnumerateArray().Select(s => s.GetProperty("name").GetString() + " " + s.GetProperty("url").GetString())] : [];
        Assert.Equal(["Tonight /alpha/plan"], await OffersAsync());

        using var parent = await foyer.ApiAsync("parent");
        (await parent.PutAsJsonAsync("/v1/parts/alpha", new { on = false }, Ct)).EnsureSuccessStatusCode();
        await Arrangement.SettleAsync();
        Assert.Empty(await OffersAsync());
    }

    /// <summary>The API can stop taking a session's token before the session ends. The change waits for them to sign in again.</summary>
    [Fact]
    public async Task A_change_the_api_refused_to_hear_isnt_counted_as_done()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Auth:Audience=someone-else");
        var alex = await foyer.SignInAsync("alex");
        var token = TokenField().Match(await alex.GetStringAsync("/denied", Ct)).Groups[1].Value;
        var id = Guid.NewGuid().ToString();
        async Task<HttpResponseMessage> SendAsync()
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/settings/part") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("id", "alpha"), KeyValuePair.Create("on", "false")]) };
            post.Headers.Add("X-Foyer-Change", id);
            return await alex.SendAsync(post, Ct);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync()).StatusCode);
        // Signed out by that: asked to sign in, and never told it's already done.
        alex = await foyer.SignInAsync("alex");
        token = TokenField().Match(await alex.GetStringAsync("/denied", Ct)).Groups[1].Value;
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync()).StatusCode);
    }

    /// <summary>A phone that hears nothing sends it again while the first is still on its way.</summary>
    [Fact]
    public async Task A_change_sent_many_times_at_once_is_done_once()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var token = TokenField().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        var id = Guid.NewGuid().ToString();
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/alpha/notes/add") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("text", "Once")]) };
            post.Headers.Add("X-Foyer-Change", id);
            using var answer = await alex.SendAsync(post, Ct);
            return answer.StatusCode;
        }));
        Assert.Single(answers, HttpStatusCode.Redirect);
        Assert.Equal(7, answers.Count(a => a == HttpStatusCode.NoContent));
    }

    /// <summary>Sent again while the first is still being looked at, it once heard "done" of one that was then refused, and the phone forgot it.</summary>
    [Fact]
    public async Task A_change_sent_many_times_at_once_and_refused_is_never_called_done()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var token = TokenField().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        var id = Guid.NewGuid().ToString();
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/alpha/notes/add") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("text", "refuse")]) };
            post.Headers.Add("X-Foyer-Change", id);
            using var answer = await alex.SendAsync(post, Ct);
            return answer.Headers.Location?.ToString() ?? answer.StatusCode.ToString();
        }));
        Assert.All(answers, a => Assert.Contains("error=", a));
    }

    /// <summary>Somebody goes to another page while their phone is sending: wherever the server had got to, the next one has to be done or refused, and not be called done.</summary>
    [Fact]
    public async Task A_change_broken_off_on_its_way_isnt_called_done()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var token = TokenField().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        async Task<string> SendAsync(string id, CancellationToken ct)
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/alpha/notes/add") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("text", "refuse")]) };
            post.Headers.Add("X-Foyer-Change", id);
            using var answer = await alex.SendAsync(post, ct);
            return answer.Headers.Location?.ToString() ?? answer.StatusCode.ToString();
        }

        for (var i = 0; i < 150; i++)
        {
            var id = Guid.NewGuid().ToString();
            using var gone = new CancellationTokenSource(TimeSpan.FromMilliseconds(1 + i % 30 * 0.5));
            try { await SendAsync(id, gone.Token); } catch (OperationCanceledException) { }
            Assert.Contains("error=", await SendAsync(id, Ct));
        }
    }

    /// <summary>Refused by its form, it comes back with why. If that answer is lost, sending it again has to say why again.</summary>
    [Fact]
    public async Task A_change_refused_on_its_page_is_refused_again_not_called_done()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        var token = TokenField().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        async Task<string> SendAsync(string id, string text)
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/alpha/notes/add") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("text", text)]) };
            post.Headers.Add("X-Foyer-Change", id);
            var answer = await alex.SendAsync(post, Ct);
            return $"{(int)answer.StatusCode} {answer.Headers.Location?.OriginalString}";
        }

        var (refused, kept) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        for (var i = 0; i < 2; i++) Assert.Equal("302 /alpha/notes?week=1&error=Too%20long", await SendAsync(refused, "refuse"));
        Assert.Equal("302 /alpha/notes", await SendAsync(kept, "Fine"));
        Assert.Equal("204 ", await SendAsync(kept, "Fine"));
    }

    /// <summary>A phone may still hold what was done to a part's records before they were replaced whole. The same ids are in the new ones, so it's refused, with why.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task What_was_kept_before_a_parts_records_were_replaced_isnt_done_to_the_new_ones(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        var token = TokenField().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        async Task<string> SendAsync(string text, DateTimeOffset? made, bool change = true, bool live = true)
        {
            using var post = new HttpRequestMessage(HttpMethod.Post, "/alpha/notes/add") { Content = new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token), KeyValuePair.Create("text", text)]) };
            if (change) post.Headers.Add("X-Foyer-Change", Guid.NewGuid().ToString());
            if (live) post.Headers.Add("X-Foyer-Live", "1");
            if (made is { } at) post.Headers.Add("X-Foyer-Made", at.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            return Uri.UnescapeDataString((await alex.SendAsync(post, Ct)).Headers.Location?.OriginalString ?? "");
        }

        var replaced = DateTimeOffset.UtcNow.AddMinutes(-10);
        Assert.Equal("/alpha/notes", await SendAsync("never replaced", null));
        await using (var db = Npgsql.NpgsqlDataSource.Create(foyer.Database))
        {
            await using var say = db.CreateCommand($"COMMENT ON SCHEMA alpha IS 'Replaced {replaced:yyyy-MM-ddTHH:mm:ss.fffZ}'");
            await say.ExecuteNonQueryAsync(Ct);
        }

        const string why = "/?error=It was done before Alpha's records were replaced. If it's still wanted, do it again.";
        Assert.Equal(why, await SendAsync("before", replaced.AddMinutes(-1)));
        Assert.Equal(why, await SendAsync("who knows when", null));
        Assert.Equal(why, await SendAsync("with no id, as ticks are", null, change: false));
        Assert.Equal("/alpha/notes", await SendAsync("since", replaced.AddMinutes(1)));
        Assert.Equal("/alpha/notes", await SendAsync("pressed just now", null, change: false, live: false));
        var notes = await alex.GetStringAsync("/alpha/notes", Ct);
        Assert.DoesNotContain("who knows when", notes, StringComparison.Ordinal);
        Assert.Contains("pressed just now", notes, StringComparison.Ordinal);
    }

    /// <summary>A sign-in come back to in another browser has nothing to finish: it's tried again once, then left to the person.</summary>
    [Fact]
    public async Task A_sign_in_that_cant_be_finished_is_tried_again_once()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        using var browser = foyer.NewBrowser();
        async Task<string> ComeBackAsync() => (await browser.GetAsync("/signin-oidc?code=x&state=y", Ct)).Headers.Location!.OriginalString;
        Assert.Equal("/", await ComeBackAsync());
        Assert.Equal("/denied?unfinished=1", await ComeBackAsync());
        Assert.Contains("Sign in again", await browser.GetStringAsync("/denied?unfinished=1", Ct));
        Assert.Equal("/", await ComeBackAsync());
    }

    [Fact]
    public async Task What_was_lost_or_failed_is_said_and_trying_again_goes_to_the_same_page()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        Assert.Contains("your last change wasn't saved", await alex.GetStringAsync("/alpha/plan?unsaved=1", Ct));
        Assert.DoesNotContain("your last change", await alex.GetStringAsync("/alpha/plan", Ct));
        Assert.Contains("href=\"/alpha/fails?week=2\"", await (await alex.GetAsync("/alpha/fails?week=2", Ct)).Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The token that says who signed in names the same audience, and isn't for the API.</summary>
    [Fact]
    public async Task The_api_refuses_a_token_without_foyers_scope()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Auth:Scopes:0=api://foyer/access_as_user");
        using var api = await foyer.ApiAsync("parent");
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync("/v1/people", Ct)).StatusCode);
    }

    /// <summary>The provider's token here lasts twelve hours.</summary>
    [Fact]
    public async Task A_session_has_a_longest_however_long_the_sign_ins_token()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, "--Auth:LongestSession=00:00:03", "--Home:SignedInIdle=0");
        var alex = await foyer.SignInAsync("alex");
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/", Ct)).StatusCode);
        await Task.Delay(TimeSpan.FromSeconds(3.5), Ct);
        Assert.Equal(HttpStatusCode.Redirect, (await alex.GetAsync("/", Ct)).StatusCode);
    }

    /// <summary>Its cookie was cleared, or the page had been open too long: a page says so, with a way back. It was an empty one.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task A_form_without_its_token_is_refused_on_a_page(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        foreach (var path in new[] { "/search", "/people/new", "/alpha/notes" })
        {
            var r = await alex.PostAsync(path, new FormUrlEncodedContent([new("q", "roast"), new("_handler", path == "/search" ? "search" : "person")]), Ct);
            var text = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(Ct));
            Assert.True(r.StatusCode == HttpStatusCode.BadRequest && text.Contains("That didn't save") && text.Contains("id=\"app\""), $"{path}: {(int)r.StatusCode} {text.Length}");
        }
    }

    /// <summary>A part's own short answer to a form, saying what's wrong with it, is left as it is.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_a_part_says_is_wrong_with_a_form_is_kept(bool split)
    {
        await using var foyer = await Arrangement.StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        var token = FormToken().Match(await alex.GetStringAsync("/alpha/notes", Ct)).Groups[1].Value;
        var r = await alex.PostAsync("/alpha/notes/add", new FormUrlEncodedContent([new("text", "short"), new("__RequestVerificationToken", token)]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("<p class=\"err\">Only 1 portion is left.</p>", (await r.Content.ReadAsStringAsync(Ct)).Trim());
    }

    [Fact]
    public async Task Signing_out_takes_the_forms_own_token()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: false);
        var alex = await foyer.SignInAsync("alex");
        Assert.Equal(HttpStatusCode.BadRequest, (await alex.PostAsync("/signout", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alex.GetAsync("/", Ct)).StatusCode);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex FormToken();

    [GeneratedRegex("\"(/(?:_foyer/|manifest)[^\"?]+\\.[a-z0-9]+)\"")]
    private static partial Regex KeptFile();

    [GeneratedRegex("(?:src|href)=\"(/_foyer/[^\"?]+\\.(?:js|css))")]
    private static partial Regex PageFile();
}
