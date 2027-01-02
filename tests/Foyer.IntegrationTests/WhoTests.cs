using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Foyer.Chores;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>Whose a sign-in is, said once by its owner and by an adult (ADR-0014).</summary>
public sealed partial class WhoTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public static TheoryData<bool> Both => new(false, true);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenField();

    /// <summary>Beta opens only to those let in, and Alex may let themselves in.</summary>
    private static Task<Arrangement> StartAsync(Services services, bool split) =>
        Arrangement.StartAsync(services, split, null, () => [new StandIns.Alpha(), new StandIns.Beta { Info = new StandIns.Beta().Info with { StartsClosed = true } }], null, "--Home:FirstIn=alex");

    [Theory, MemberData(nameof(Both))]
    public async Task Until_they_say_who_they_are_nothing_opens_and_nothing_is_changed(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        await AddAsync(alex, "Robin", 2);
        await AddAsync(alex, "Baby", 1, never: true);
        await Arrangement.SettleAsync();
        var before = await SqlAsync(data, "SELECT count(*) FROM home.people");

        var browser = await foyer.SignInAsync("sam jones", "/alpha/plan");
        foreach (var path in new[] { "/", "/alpha/plan", "/people", "/people/new", "/settings", "/attention", "/search", "/nothing" })
        {
            var sent = await browser.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            Assert.StartsWith("/who?to=" + Uri.EscapeDataString(path), sent.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        }

        // A piece of a page can't be the question; htmx is told to go to it.
        using var piece = new HttpRequestMessage(HttpMethod.Get, "/alpha/plan") { Headers = { { "HX-Request", "true" } } };
        Assert.StartsWith("/who", (await browser.SendAsync(piece, Ct)).Headers.GetValues("HX-Redirect").Single());

        var page = WebUtility.HtmlDecode(await browser.GetStringAsync("/who", Ct));
        Assert.Contains("I'm Sam", page);
        Assert.DoesNotContain("I'm Robin", page);
        Assert.DoesNotContain("Baby", page);
        Assert.DoesNotContain("I'm alex", page);
        Assert.DoesNotContain("href=\"/alpha/", page);

        // Pages for anybody are still there, with none of the household's around them.
        foreach (var path in new[] { "/denied", "/error/404" })
        {
            var anyones = await browser.GetStringAsync(path, Ct);
            Assert.DoesNotContain("href=\"/alpha/", anyones);
            Assert.DoesNotContain("href=\"/settings\"", anyones);
        }

        // What a phone kept while offline stays on the phone until they've answered: an answer of 500 or more is what does it.
        using var queued = new HttpRequestMessage(HttpMethod.Post, "/alpha/notes/add") { Content = new FormUrlEncodedContent([]), Headers = { { "X-Foyer-Change", Guid.NewGuid().ToString() } } };
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.SendAsync(queued, Ct)).StatusCode);
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.sent_changes"));

        // An app and an assistant with a sign-in that isn't known are told to go to a browser.
        using var app = await foyer.ApiAsync("parent");
        foreach (var path in new[] { "/v1/people", "/v1/parts", "/alpha/v1/meals" })
        {
            var refused = await app.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("say who you are", await refused.Content.ReadAsStringAsync(Ct));
        }

        using var assistant = await foyer.AssistantAsync("parent");
        Assert.Equal(HttpStatusCode.Forbidden, (await assistant.PostAsJsonAsync("/mcp", new { }, Ct)).StatusCode);
        Assert.Equal(before, await SqlAsync(data, "SELECT count(*) FROM home.people"));
        Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.sign_ins"));
    }

    /// <summary>What a container keeps for a second says there's nobody they could be: the database is asked before anyone is let past as new.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Someone_added_a_moment_ago_is_asked_about(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        var alex = await foyer.SignInAsync("alex");
        using var app = await foyer.ApiAsync("parent");
        await Arrangement.SettleAsync();
        // Nobody they could be.
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/alpha/v1/notes", Ct)).StatusCode);
        await AddAsync(alex, "Sam", 1);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/alpha/v1/notes", Ct)).StatusCode);
    }

    /// <summary>The one that matters: saying "I'm Sam" gives what anyone new has, whatever had been said of Sam, until an adult confirms it.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Saying_who_you_are_never_gives_more_than_anyone_new_has(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        Assert.Contains("saved=1", await SayAsync(alex, await IdAsync(data, "alex"), "beta", true));

        // Nobody can be given anything before they have a sign-in...
        Assert.Contains("changed=", await SayAsync(alex, sam, "beta", true));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.person_access WHERE person_id = '{sam}' AND allowed"));
        // ...and were it there all the same, it isn't theirs. What's closed to Sam stays closed.
        await SqlAsync(data, $"INSERT INTO home.person_access VALUES ('{sam}', 'beta', true, now()), ('{sam}', 'alpha.notes', true, now()), ('{sam}', 'alpha.menu', false, now())");
        await SqlAsync(data, $"INSERT INTO home.push_devices (id, person_id, endpoint, p256dh, auth, label, enabled, is_adult, created_at, failures) SELECT gen_random_uuid(), '{sam}', 'https://push.example/old', 'x', 'x', 'Old', true, true, now(), 0");

        var browser = await foyer.SignInAsync("someone else");
        Assert.EndsWith("/alpha/plan", await PostAsync(browser, "/who", "/who", ("person", sam), ("to", "/alpha/plan")));
        await Arrangement.SettleAsync();
        Assert.Contains("aria-label=\"Sam: your menu\"", await browser.GetStringAsync("/alpha/plan", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/beta/week", Ct)).StatusCode);
        Assert.Equal("alpha.menu:false", await SqlAsync(data, $"SELECT string_agg(what || ':' || allowed, ',') FROM home.person_access WHERE person_id = '{sam}'"));
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.push_devices"));

        // Not by an adult's tick, nor by closing a part with them among its adults, nor by their own yes.
        Assert.Contains("changed=", await SayAsync(alex, sam, "beta", true));
        await PostAsync(alex, "/settings", "/settings/part", ("id", "alpha"), ("on", "true"), ("who", "let-in"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.person_access WHERE person_id = '{sam}' AND allowed"));
        Assert.Contains("/denied", await PostAsync(browser, "/people", "/people/sign-in/confirm", ("id", sam)));
        Assert.DoesNotContain("Is this Sam?", await browser.GetStringAsync("/attention", Ct));

        // The adults are told, and by what the sign-in calls itself.
        var look = await alex.GetStringAsync("/attention", Ct);
        Assert.Contains("Is this Sam?", look);
        Assert.Contains("&quot;someone&quot; (someone else)", look);
        // Theirs to see, and nobody else's: not a child's, nor the one's waiting.
        var child = await foyer.SignInAsync("child-kit");
        foreach (var other in new[] { child, browser }) Assert.DoesNotContain("someone else", await other.GetStringAsync("/people", Ct));
        Assert.Contains("waiting", await alex.GetStringAsync("/attention/count", Ct));
        Assert.EndsWith("/attention", await PostAsync(alex, "/attention", "/people/sign-in/confirm", ("id", sam)));
        Assert.Equal("", await SqlAsync(data, $"SELECT username FROM home.sign_ins WHERE person_id = '{sam}'"));
        Assert.DoesNotContain("Is this Sam?", await alex.GetStringAsync("/attention", Ct));
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/beta/week", Ct)).StatusCode);
        // Confirmed, they can be let in.
        Assert.Contains("saved=1", await SayAsync(alex, sam, "beta", true));
        await Arrangement.SettleAsync();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/beta/week", Ct)).StatusCode);
    }

    /// <summary>"I'm not here yet" is no way round what an adult closed: with somebody they could have been, the adults are shown who came.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Someone_new_who_could_have_been_somebody_here_is_shown_to_the_adults(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        // Nobody they could be: nothing to look at.
        await foyer.SignInAsync("kim");
        Assert.DoesNotContain("new here?", await alex.GetStringAsync("/attention", Ct));

        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        await SqlAsync(data, $"INSERT INTO home.person_access VALUES ('{sam}', 'alpha.menu', false, now())");
        var browser = await foyer.SignInAsync("sam jones");
        await PostAsync(browser, "/who", "/who", ("person", ""), ("to", "/"));
        var made = await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'sam jones'");
        Assert.NotEqual(sam, made);
        await CantManageAsync(browser, data, made);

        var look = await alex.GetStringAsync("/attention", Ct);
        Assert.Contains("new here?", look);
        Assert.Contains("&quot;sam&quot; (sam jones)", look);
        Assert.Contains($"/people/{made}#sign-in", look);
        Assert.DoesNotContain("new here?", await browser.GetStringAsync("/attention", Ct));

        // It's Sam after all: what's closed to Sam is closed to them.
        Assert.DoesNotContain("error=", await PostAsync(alex, "/people/" + made, "/people/sign-in/move", ("id", made), ("to", sam)));
        Assert.Equal("sam jones", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{sam}'"));
        Assert.Equal("alpha.menu:false", await SqlAsync(data, $"SELECT string_agg(what || ':' || allowed, ',') FROM home.person_access WHERE person_id = '{sam}'"));
        Assert.DoesNotContain("new here?", await alex.GetStringAsync("/attention", Ct));
        // They were only there for the sign-in, and held nothing.
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.people WHERE id = '{made}'"));

        // Another really is new, and an adult says so once. They could have been Robin.
        await AddAsync(alex, "Robin", 1);
        var pat = await foyer.SignInAsync("pat");
        await PostAsync(pat, "/who", "/who", ("person", ""), ("to", "/"));
        var id = await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'pat'");
        Assert.EndsWith("/attention", await PostAsync(alex, "/attention", "/people/sign-in/confirm", ("id", id)));
        Assert.Equal("false", await SqlAsync(data, $"SELECT unconfirmed::text FROM home.sign_ins WHERE person_id = '{id}'"));
        Assert.DoesNotContain("new here?", await alex.GetStringAsync("/attention", Ct));
    }

    [Fact]
    public async Task An_adult_says_no_and_they_are_someone_new_and_arent_asked_again()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        var browser = await foyer.SignInAsync("pat");
        await PostAsync(browser, "/who", "/who", ("person", sam), ("to", "/"));
        await PostAsync(alex, "/attention", "/people/sign-in/move", ("id", sam), ("to", "new"), ("from", "attention"));
        Assert.Contains("aria-label=\"pat: your menu\"", await (await foyer.SignInAsync("pat")).GetStringAsync("/", Ct));
        Assert.Equal("", await SqlAsync(data, "SELECT subject FROM home.people WHERE name = 'Sam'"));
        Assert.DoesNotContain("Is this", await alex.GetStringAsync("/attention", Ct));

        // The real Sam comes, and chooses among those left. Chosen meanwhile by another, Sam is no longer there to choose.
        var (real, late) = (await foyer.SignInAsync("samantha"), await foyer.SignInAsync("quick"));
        var token = await TokenAsync(late, "/who");
        await PostAsync(real, "/who", "/who", ("person", sam), ("to", "/"));
        var answer = await late.PostAsync("/who", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("person", sam), new("to", "/")]), Ct);
        Assert.StartsWith("/who", answer.Headers.Location!.OriginalString);
        Assert.Equal("samantha", await SqlAsync(data, "SELECT subject FROM home.people WHERE name = 'Sam'"));
    }

    /// <summary>Moving a sign-in is no way into a part, nor out of one for others to use, and private things aren't left behind.</summary>
    [Fact]
    public async Task A_sign_in_that_moves_takes_whats_private_and_leaves_what_was_given()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        var gran = await foyer.SignInAsync("gran");
        await foyer.SignInAsync("sam");
        await AddAsync(alex, "Samantha", 1);
        await AddAsync(alex, "Baby", 1, never: true);
        var (sam, samantha, me) = (await IdAsync(data, "sam"), await IdAsync(data, "Samantha"), await IdAsync(data, "alex"));
        await SayAsync(alex, me, "beta", true);
        await SayAsync(alex, sam, "beta", true);
        await SqlAsync(data, $"INSERT INTO home.person_access VALUES ('{sam}', 'alpha.menu', false, now())");
        await SqlAsync(data, $"INSERT INTO home.lumen_use (person_id, day, answers, tokens_sent, tokens_written) VALUES ('{sam}', current_date, 1, 1, 1)");
        await SqlAsync(data, "UPDATE home.sign_ins SET object_id = 'oid-sam' WHERE subject = 'sam'");
        Task<string> MoveAsync(HttpClient who, string id, string to) => PostAsync(who, "/people/" + id, "/people/sign-in/move", ("id", id), ("to", to));

        // Gran isn't in Beta: she can't put Sam out of it this way. Nor to someone who signs in already, or never will.
        Assert.Contains("error=", await MoveAsync(gran, sam, samantha));
        Assert.Contains("error=", await MoveAsync(alex, sam, me));
        Assert.Contains("error=", await MoveAsync(alex, sam, await IdAsync(data, "Baby")));
        // A form without a choice changes nothing.
        Assert.Contains("error=", await MoveAsync(alex, sam, ""));
        Assert.Equal("sam", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{sam}'"));

        Assert.EndsWith(samantha, await MoveAsync(alex, sam, samantha));
        Assert.Equal("oid-sam alex false", await SqlAsync(data, $"SELECT object_id || ' ' || linked_by || ' ' || unconfirmed FROM home.sign_ins WHERE person_id = '{samantha}' AND subject = 'sam'"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.person_access WHERE person_id IN ('{sam}', '{samantha}') AND allowed"));
        Assert.Equal("1", await SqlAsync(data, $"SELECT count(*) FROM home.person_access WHERE person_id = '{samantha}' AND what = 'alpha.menu' AND NOT allowed"));
        Assert.Equal(samantha, await SqlAsync(data, "SELECT person_id FROM home.lumen_use"));
        Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.access_changes WHERE part = 'beta' AND who = 'sam' AND NOT allowed"));
        var now = await foyer.SignInAsync("sam");
        await Arrangement.SettleAsync();
        Assert.Contains("aria-label=\"Samantha: your menu\"", await now.GetStringAsync("/", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await now.GetAsync("/beta/week", Ct)).StatusCode);
        // The last adult in stays in: not even their own sign-in takes them out.
        Assert.Contains("error=", await MoveAsync(alex, me, "new"));
    }

    /// <summary>An adult already here can't become somebody else on their own word either, in one step or several, and isn't stuck when they're the only one.</summary>
    [Fact]
    public async Task Moving_ones_own_sign_in_to_somebody_here_waits_for_another_adult()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var gran = await foyer.SignInAsync("gran");
        var pat = await foyer.SignInAsync("pat");
        await AddAsync(gran, "Samantha", 1);
        var samantha = await IdAsync(data, "Samantha");
        Task<string> UnconfirmedAsync() => SqlAsync(data, "SELECT coalesce(string_agg(p.name || ' as ' || s.linked_by, ','), '') FROM home.sign_ins s JOIN home.people p ON p.id = s.person_id WHERE s.unconfirmed");
        Task<string> MoveAsync(HttpClient who, string id, string to) => PostAsync(who, "/people", "/people/sign-in/move", ("id", id), ("to", to));

        // By way of a new person first: that's nobody's place. Then to Samantha's.
        await MoveAsync(gran, await IdAsync(data, "gran"), "new");
        Assert.Equal("", await UnconfirmedAsync());
        await MoveAsync(gran, await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'gran'"), samantha);
        Assert.Equal("Samantha as gran 2", await UnconfirmedAsync());
        Assert.Contains("/denied", await PostAsync(gran, "/people", "/people/sign-in/confirm", ("id", samantha)));
        // Nor on to another's place, while there's an adult to ask.
        Assert.Contains("error=", await MoveAsync(gran, samantha, await IdAsync(data, "gran")));
        Assert.Contains("Is this Samantha?", await pat.GetStringAsync("/attention", Ct));

        // Nor can they put Pat out of the way, or change anything else that's for adults.
        await CantManageAsync(gran, data, await IdAsync(data, "pat"));

        // With Pat gone it still isn't theirs to confirm, but they can speak for somebody else, who can then speak for them.
        await SqlAsync(data, "DELETE FROM home.people WHERE name = 'pat'");
        await Arrangement.SettleAsync();
        Assert.Contains("error=", await PostAsync(gran, "/people", "/people/sign-in/confirm", ("id", samantha)));
        Assert.Equal("Samantha as gran 2", await UnconfirmedAsync());
        var back = await foyer.SignInAsync("pat");
        await PostAsync(back, "/who", "/who", ("person", await IdAsync(data, "gran")), ("to", "/"));
        Assert.Contains("Is this gran?", await gran.GetStringAsync("/attention", Ct));
        Assert.EndsWith("/attention", await PostAsync(gran, "/attention", "/people/sign-in/confirm", ("id", await IdAsync(data, "gran"))));
        Assert.EndsWith("/attention", await PostAsync(back, "/attention", "/people/sign-in/confirm", ("id", samantha)));
        Assert.Equal("", await UnconfirmedAsync());
    }

    /// <summary>What's for adults is for those who are who they say. What was closed to Sam isn't theirs to open.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task One_not_confirmed_changes_nothing_for_anybody(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        await AddAsync(alex, "Robin", 2);
        var sam = await IdAsync(data, "Sam");
        await SayAsync(alex, sam, "alpha.menu", false);
        var browser = await foyer.SignInAsync("someone else");
        await PostAsync(browser, "/who", "/who", ("person", sam), ("to", "/"));
        await CantManageAsync(browser, data, await IdAsync(data, "Robin"));
        Assert.Contains("/denied", await PostAsync(browser, "/people", "/people/access", ("id", sam), ("shown", "alpha.menu"), ("on", "alpha.menu")));
        Assert.Equal("alpha.menu:false", await SqlAsync(data, $"SELECT string_agg(what || ':' || allowed, ',') FROM home.person_access WHERE person_id = '{sam}'"));

        await PostAsync(alex, "/attention", "/people/sign-in/confirm", ("id", sam));
        Assert.Contains("/settings/part", await browser.GetStringAsync("/settings/apps", Ct));
        Assert.Contains("href=\"/setup\"", await browser.GetStringAsync("/", Ct));
    }

    private static async Task CantManageAsync(HttpClient who, NpgsqlDataSource data, string somebody)
    {
        var before = await SqlAsync(data, "SELECT string_agg(id || name, ',' ORDER BY id) FROM home.people");
        foreach (var page in new[] { "/people/new", "/people/" + somebody }) Assert.Contains("/denied", (await who.GetAsync(page, Ct)).Headers.Location?.OriginalString);
        // Their own settings, and none of the home's.
        Assert.DoesNotContain("/settings/part", await who.GetStringAsync("/settings", Ct));
        Assert.EndsWith("/settings", (await who.GetAsync("/settings/apps", Ct)).Headers.Location?.OriginalString);
        // What everyone has opens, without what an adult is offered there.
        foreach (var page in new[] { "/", "/calendar", "/calendar/shows", "/settings", "/people" }) Assert.DoesNotContain("href=\"/setup\"", await who.GetStringAsync(page, Ct));
        foreach (var page in new[] { "/setup", "/moving" }) Assert.Contains("/denied", (await who.GetAsync(page, Ct)).Headers.Location?.OriginalString);
        Assert.Contains("/denied", await PostAsync(who, "/people", "/people/remove", ("id", somebody)));
        Assert.Contains("/denied", await PostAsync(who, "/people", "/settings/part", ("id", "alpha"), ("on", "false")));
        Assert.Contains("/denied", await PostAsync(who, "/people", "/people/access", ("id", somebody), ("shown", "alpha"), ("was", "alpha")));
        Assert.Equal(before, await SqlAsync(data, "SELECT string_agg(id || name, ',' ORDER BY id) FROM home.people"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.person_access WHERE person_id = '{somebody}'"));
    }

    /// <summary>Whoever said they were somebody by mistake can always say they aren't: it gives them nobody's place.</summary>
    [Fact]
    public async Task One_not_confirmed_can_give_the_place_up()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        var pat = await foyer.SignInAsync("pat");
        await PostAsync(pat, "/who", "/who", ("person", sam), ("to", "/"));
        Assert.DoesNotContain("error=", await PostAsync(pat, "/people", "/people/sign-in/move", ("id", sam), ("to", "new")));

        // A child too, and only while nobody has confirmed it.
        await AddAsync(alex, "Kit", 2);
        var kit = await IdAsync(data, "Kit");
        var child = await foyer.SignInAsync("child-someone");
        await PostAsync(child, "/who", "/who", ("person", kit), ("to", "/"));
        Assert.Contains("I'm not", await child.GetStringAsync("/people", Ct));
        Assert.DoesNotContain("/denied", await PostAsync(child, "/people", "/people/sign-in/move", ("id", kit), ("to", "new"), ("from", "people")));
        var now = await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'child-someone'");
        Assert.NotEqual(kit, now);
        using var again = await child.PostAsync("/people/sign-in/move", new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(child, "/people")), new("id", now), new("to", "new")]), Ct);
        Assert.Equal(now, await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'child-someone'"));
        // They're new by their own word, so the adults are asked about it.
        Assert.Equal("pat true", await SqlAsync(data, "SELECT p.name || ' ' || s.unconfirmed FROM home.sign_ins s JOIN home.people p ON p.id = s.person_id WHERE s.subject = 'pat'"));
    }

    /// <summary>Foyer registered afresh gives everyone another subject. Entra's lasting id still says who they are.</summary>
    [Fact]
    public async Task A_lasting_id_finds_someone_under_a_new_subject_and_anothers_subject_gets_nobody_in()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await foyer.SignInAsync("alex");
        await foyer.SignInAsync("sam");
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<Foyer.Host.Home.PersonDirectory>();
        Foyer.Host.Home.SignIn As(string subject, string? oid, string? issuer = null) => new(subject, "Sam", true, issuer ?? services.Issuer, oid);

        var sam = await directory.EnsureAsync(As("sam", "oid-sam"), Ct);
        // Only signing in writes the new one down, and the session from before never puts its own back.
        Assert.Null(await directory.FindAsync(As("sam-afresh", "oid-sam"), false, Ct));
        Assert.Equal(sam.Id, (await directory.FindAsync(As("sam-afresh", "oid-sam"), true, Ct))!.Id);
        Assert.Null(await directory.FindAsync(As("sam", "oid-sam"), false, Ct));
        Assert.Equal("sam-afresh sam-afresh", await SqlAsync(data, $"SELECT p.subject || ' ' || s.subject FROM home.people p JOIN home.sign_ins s ON s.person_id = p.id WHERE p.id = '{sam.Id}'"));

        Assert.Null(await directory.FindAsync(As("sam-afresh", "oid-other"), true, Ct));
        Assert.Null(await directory.FindAsync(As("sam-afresh", null, "https://elsewhere.example"), true, Ct));
        Assert.Equal("2", await SqlAsync(data, "SELECT count(*) FROM home.people"));
    }

    /// <summary>
    /// The methods' own policy asks before their turn comes. While they waited their sign-in may have been moved to somebody by their own word, so it's asked again inside, of who they are by then.
    /// </summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Someone_who_became_somebody_else_while_they_waited_says_nothing_of_others(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        var pat = await foyer.SignInAsync("pat");
        await AddAsync(alex, "Sam", 1);
        await AddAsync(alex, "Robin", 1);
        var (was, sam) = (await PersonAsync(foyer, "pat"), Guid.Parse(await IdAsync(data, "Sam")));
        await PostAsync(pat, "/people/" + was.Id, "/people/sign-in/move", ("id", was.Id.ToString()), ("to", sam.ToString()));
        var now = await PersonAsync(foyer, "Sam");
        Assert.Equal("1", await SqlAsync(data, $"SELECT count(*) FROM home.sign_ins WHERE person_id = '{sam}' AND unconfirmed"));

        foreach (var me in new[] { was, now })
        {
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<SignIns>().ConfirmAsync(sam, me, user, Ct));
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<SignIns>().MustSayAsync(me, user, Ct));
        }

        await RefusedAsync(foyer, async (s, user) => await s.GetRequiredService<Merging>().MoveSignInAsync(sam, Guid.Parse(await IdAsync(data, "Robin")), was, user, Ct));
        Assert.Equal("pat", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{sam}'"));
        Assert.Equal("1", await SqlAsync(data, $"SELECT count(*) FROM home.sign_ins WHERE person_id = '{sam}' AND unconfirmed"));
        // Nor at the door.
        await CantManageAsync(pat, data, await IdAsync(data, "Robin"));
    }

    private static async Task<PersonEntity> PersonAsync(Arrangement foyer, string name)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HomeDbContext>().People.AsNoTracking().SingleAsync(p => p.Name == name, Ct);
    }

    /// <summary>Past the methods' policy, as one who was let by it a moment before.</summary>
    private static async Task RefusedAsync(Arrangement foyer, Func<IServiceProvider, ClaimsPrincipal, Task> act)
    {
        await using var scope = foyer.Front.Services.CreateAsyncScope();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "pat"), new(Roles.ClaimType, Roles.Adult)], "test"));
        var no = await Assert.ThrowsAsync<RpcException>(() => act(scope.ServiceProvider, user));
        Assert.Equal(StatusCode.InvalidArgument, no.StatusCode);
    }

    /// <summary>What's private goes with the sign-in, and the next to have that place doesn't get it.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_someone_chose_goes_with_their_sign_in(bool split)
    {
        await using var foyer = await WithChoresAsync(split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await foyer.SignInAsync("gran");
        await AddAsync(alex, "Pat", 1);
        var (me, gran, pat) = (Guid.Parse(await IdAsync(data, "alex")), Guid.Parse(await IdAsync(data, "gran")), Guid.Parse(await IdAsync(data, "Pat")));
        await foyer.Front.Services.GetRequiredService<HouseholdSettings>().WriteAsync([SettingChange.Value("home.time_zone", From.Person, "Asia/Tokyo", gran), SettingChange.Value("alpha.dinner.on", From.Person, "false", gran)],
            new(Standing.Adult, Runs: true, IsAssistant: false, new HashSet<string>(), gran), Ct);

        await PostAsync(alex, "/people", "/people/sign-in/move", ("id", gran.ToString()), ("to", pat.ToString()));

        Assert.Equal("gran", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{pat}'"));
        Assert.Equal("alpha.dinner.on=false,home.time_zone=Asia/Tokyo", await SqlAsync(data, $"SELECT string_agg(setting || '=' || value, ',' ORDER BY setting) FROM home.setting_values WHERE person_id = '{pat}'"));
        Assert.Equal("", await SqlAsync(data, $"SELECT string_agg(setting, ',') FROM home.setting_values WHERE person_id = '{gran}' AND value IS NOT NULL"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.setting_changes WHERE person_id = '{gran}'"));
        Assert.Equal(pat.ToString(), await SqlAsync(data, "SELECT string_agg(person_id::text, ',') FROM home.notification_choices"));
        Assert.Equal(pat.ToString(), await SqlAsync(data, "SELECT string_agg(id::text, ',') FROM home.people WHERE time_zone IS NOT NULL"));
    }

    private Task<Arrangement> WithChoresAsync(bool split) => Arrangement.StartAsync(services, split, ["alpha", "chores"], () => [new StandIns.Alpha(), new ChoresPart()], null, "--Home:FirstIn=alex");

    private static async Task AddAsync(HttpClient who, string name, int role, bool never = false) =>
        await PostAsync(who, "/people/new", "/people/new", [("_handler", "person"), ("Form.Name", name), ("Form.Role", $"{role}"), ("Form.Colour", "2"), .. never ? [("Form.NeverSignsIn", "true")] : Array.Empty<(string, string)>()]);

    private static async Task<string> SayAsync(HttpClient adult, string person, string what, bool on) =>
        await PostAsync(adult, "/people/" + person, "/people/access", ("id", person), ("shown", what), (on ? "on" : "was", what));

    /// <summary>Where it went.</summary>
    private static async Task<string> PostAsync(HttpClient who, string page, string to, params (string, string)[] fields)
    {
        var answer = await who.PostAsync(to, new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(who, page)), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        return answer.Headers.Location!.OriginalString;
    }

    private static async Task<string> TokenAsync(HttpClient who, string page) => TokenField().Match(await who.GetStringAsync(page, Ct)).Groups[1].Value;

    private static Task<string> IdAsync(NpgsqlDataSource data, string name) => SqlAsync(data, $"SELECT id FROM home.people WHERE name = '{name}'");

    private static async Task<string> SqlAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }
}
