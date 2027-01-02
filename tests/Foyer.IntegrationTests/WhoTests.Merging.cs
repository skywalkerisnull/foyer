using System.Net;
using System.Net.Http.Json;
using Foyer.Chores;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Foyer.Tests;

/// <summary>Removing people, making two one, and saying who a part's own people are.</summary>
public sealed partial class WhoTests
{
    private static Task<string> PayerAsync(NpgsqlDataSource data, string id, string name, string? person = null) =>
        SqlAsync(data, $"INSERT INTO beta.payers VALUES ('{id}', '{name}', {(person is null ? "NULL" : $"'{person}'")})");

    private static string Said(string to) => Uri.UnescapeDataString(to);

    [Theory, MemberData(nameof(Both))]
    public async Task Someone_a_part_has_something_of_isnt_removed(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var gran = await foyer.SignInAsync("gran");
        await AddAsync(gran, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        await PayerAsync(data, "p1", "Samuel", sam);
        Task<string> RemoveAsync() => PostAsync(gran, "/people", "/people/remove", ("id", sam));

        // Gran can't open Beta. It answers all the same, and only its name is said.
        Assert.Contains("Beta has something of Sam's. Take them out of it there first.", Said(await RemoveAsync()));
        // Turned off in Settings, it's asked all the same: what it has is still there.
        await TurnOffAsync(data, "alpha", "beta");
        Assert.Contains("Beta has something of Sam's", Said(await RemoveAsync()));
        await SqlAsync(data, "UPDATE beta.payers SET person_id = NULL");
        // Only one that can't be reached can't say.
        if (split)
        {
            await foyer.StopOneAsync("beta");
            Assert.Contains("Beta can't be reached", Said(await RemoveAsync()));
            await foyer.StartOneAsync("beta");
        }

        Assert.NotEqual("", await IdAsync(data, "Sam"));
        // Both are still off, and in nobody's way.
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.parts WHERE is_on"));
        Assert.Equal("/people", await RemoveAsync());
        Assert.Equal("", await IdAsync(data, "Sam"));
    }

    private static async Task TurnOffAsync(NpgsqlDataSource data, params string[] parts)
    {
        foreach (var part in parts) await SqlAsync(data, $"UPDATE home.parts SET is_on = false WHERE id = '{part}'");
        await Arrangement.SettleAsync();
    }

    [Theory, MemberData(nameof(Both))]
    public async Task What_a_part_thats_off_has_moves_too_and_only_one_out_of_reach_stops_it(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        await AddAsync(alex, "Sam", 1);
        await AddAsync(alex, "Samuel", 1);
        var (sam, samuel) = (await IdAsync(data, "Sam"), await IdAsync(data, "Samuel"));
        await PayerAsync(data, "p1", "Samuel", samuel);
        await TurnOffAsync(data, "alpha", "beta");
        Task<string> MergeAsync() => PostAsync(alex, "/people", "/people/merge", ("keep", sam), ("other", samuel));
        if (split)
        {
            await foyer.StopOneAsync("beta");
            Assert.Contains("Beta can't be reached", Said(await MergeAsync()));
            Assert.Equal(samuel, await IdAsync(data, "Samuel"));
            await foyer.StartOneAsync("beta");
        }

        Assert.Equal("/people/same?done=merged", await MergeAsync());
        Assert.Equal(sam, await SqlAsync(data, "SELECT person_id FROM beta.payers WHERE id = 'p1'"));
        Assert.Equal("", await IdAsync(data, "Samuel"));
    }

    /// <summary>A part's container is asked by the front and nobody else: to anyone without its proof the address isn't there.</summary>
    [Fact]
    public async Task Nobody_else_can_ask_a_part_about_people()
    {
        await using var foyer = await StartAsync(services, split: true);
        var alex = await foyer.SignInAsync("alex");
        using var app = await foyer.ApiAsync("parent");
        using var part = new HttpClient { BaseAddress = new(foyer.Of("beta").Urls.First()) };
        part.DefaultRequestHeaders.Authorization = app.DefaultRequestHeaders.Authorization;
        // The word the front sends along with anybody's request (AsItCame), or nothing would get as far as being asked for the front's own proof.
        part.DefaultRequestHeaders.Add(OwnCall.Header, foyer.Of("beta").Services.GetRequiredService<OwnCall>().Word());
        var question = new { What = 1, Person = Guid.NewGuid() };
        Assert.Equal(HttpStatusCode.NotFound, (await part.PostAsJsonAsync("/_about-people/beta", question, Ct)).StatusCode);
        using var forged = new HttpRequestMessage(HttpMethod.Post, "/_about-people/beta") { Content = JsonContent.Create(question), Headers = { { "X-Foyer-Front", "made-up" } } };
        Assert.Equal(HttpStatusCode.NotFound, (await part.SendAsync(forged, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.PostAsJsonAsync("/_about-people/beta", question, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alex.GetAsync("/_about-people/beta", Ct)).StatusCode);
    }

    [Theory, MemberData(nameof(Both))]
    public async Task Two_who_are_the_same_are_made_one_with_what_every_part_had(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        var gran = await foyer.SignInAsync("gran");
        await AddAsync(alex, "Granny", 1);
        var (keep, other) = (await IdAsync(data, "gran"), await IdAsync(data, "Granny"));
        await SqlAsync(data, $"UPDATE home.people SET birth_year = 1950 WHERE id = '{other}'");
        await SayAsync(alex, other, "alpha.menu", false);
        await PayerAsync(data, "p1", "Granny", other);
        // And what Foyer itself keeps of who did something: who the emergency number was asked of, here.
        await SqlAsync(data, $"INSERT INTO home.setup_steps (id, state, person_id, at) VALUES ('emergency', 1, '{other}', now())");
        Task<string> MergeAsync(HttpClient who, string one, string two) => PostAsync(who, "/people", "/people/merge", ("keep", one), ("other", two));

        // Two who both sign in, or are the same entry, or both have what can't be put together.
        Assert.Contains("both sign in", Said(await MergeAsync(alex, keep, await IdAsync(data, "alex"))));
        Assert.Contains("two different people", Said(await MergeAsync(alex, keep, keep)));
        await PayerAsync(data, "p2", "Gran", keep);
        Assert.Contains("can't be put together", Said(await MergeAsync(alex, keep, other)));
        await SqlAsync(data, "DELETE FROM beta.payers WHERE id = 'p2'");
        Assert.NotEqual("", await IdAsync(data, "Granny"));

        Assert.Equal("/people/same?done=merged", await MergeAsync(alex, keep, other));
        Assert.Equal("", await IdAsync(data, "Granny"));
        Assert.Equal(keep, await SqlAsync(data, "SELECT person_id FROM beta.payers WHERE id = 'p1'"));
        Assert.Equal(keep, await SqlAsync(data, "SELECT person_id FROM home.setup_steps WHERE id = 'emergency'"));
        Assert.Equal("1950", await SqlAsync(data, $"SELECT birth_year FROM home.people WHERE id = '{keep}'"));
        // What was closed to either is closed, and nothing is opened. Another adult's word needs no confirming.
        Assert.Equal("alpha.menu:false", await SqlAsync(data, $"SELECT string_agg(what || ':' || allowed, ',') FROM home.person_access WHERE person_id = '{keep}'"));
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.sign_ins WHERE unconfirmed"));
        Assert.Equal(HttpStatusCode.OK, (await gran.GetAsync("/alpha/plan", Ct)).StatusCode);
    }

    /// <summary>A part fails half way: nobody has to remember it, and anyone who may say who's who finishes it, one of the two as well.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task One_that_failed_half_way_is_shown_until_its_finished(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        var gran = await foyer.SignInAsync("gran");
        await SayAsync(alex, await IdAsync(data, "gran"), "beta", true);
        await AddAsync(alex, "Granny", 1);
        var (keep, other) = (await IdAsync(data, "gran"), await IdAsync(data, "Granny"));
        await PayerAsync(data, "p1", "Granny", other);
        await SqlAsync(data, $"INSERT INTO home.weather_place (id, town, latitude_tenths, longitude_tenths, climate, suggested_climate, set_at, next_fetch_at, failures, trouble, updated_at, source, fill_in, set_by) VALUES (1, 'Nowhere', 0, 0, 0, 0, now(), now(), 0, '', now(), 0, false, '{other}')");
        await SqlAsync(data, "CREATE FUNCTION beta.no() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''not now''; END'; CREATE TRIGGER no BEFORE UPDATE ON beta.payers FOR EACH ROW EXECUTE FUNCTION beta.no()");

        Assert.Contains("didn't answer half way through", Said(await PostAsync(alex, "/people", "/people/merge", ("keep", keep), ("other", other))));
        Assert.Contains("only half made one with", await alex.GetStringAsync("/", Ct));
        Assert.Contains("waiting", await alex.GetStringAsync("/attention/count", Ct));
        Assert.Contains("Finish it", await gran.GetStringAsync("/people/same", Ct));
        // Not while somebody is at it: it may be this very one, still running.
        await using (await foyer.Front.Services.GetRequiredService<ChangingPeople>().BeginAsync(Ct)) Assert.DoesNotContain("only half", await alex.GetStringAsync("/attention", Ct));
        // Nobody signing in for the first time can be half of somebody. They're asked all the same, so an adult looks at them.
        var who = WebUtility.HtmlDecode(await (await foyer.SignInAsync("kim lee")).GetStringAsync("/who", Ct));
        Assert.DoesNotContain("I'm Granny", who);
        Assert.Contains("I'm not here yet", who);
        // Asked for again by one of the two, it's finished and not a new question.
        Assert.Contains("didn't answer half way through", Said(await PostAsync(gran, "/people", "/people/merge", ("keep", keep), ("other", other))));
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.merge_requests"));

        await SqlAsync(data, "DROP TRIGGER no ON beta.payers");
        var half = await SqlAsync(data, "SELECT id FROM home.merges ORDER BY at LIMIT 1");
        Assert.Equal("/people/same", await PostAsync(gran, "/people", "/people/merge/approve", ("id", half), ("from", "people")));
        // Pressed twice, or by the other adult as well.
        Assert.Equal("/people/same", await PostAsync(alex, "/people", "/people/merge/approve", ("id", half), ("from", "people")));
        Assert.Equal("", await IdAsync(data, "Granny"));
        Assert.Equal(keep, await SqlAsync(data, "SELECT person_id FROM beta.payers"));
        Assert.Equal(keep, await SqlAsync(data, "SELECT set_by FROM home.weather_place"));
        Assert.DoesNotContain("only half", await alex.GetStringAsync("/attention", Ct));
    }

    /// <summary>A container was away so long that another took the turn. What it still does mustn't be kept as done: with a sign-in nothing has changed, and without one it's half way, to finish.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task One_that_lost_its_turn_meanwhile_doesnt_finish(bool signsIn)
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        if (signsIn) await foyer.SignInAsync("gran");
        else await AddAsync(alex, "gran", 1);
        await AddAsync(alex, "Granny", 1);
        var (keep, other) = (await IdAsync(data, "Granny"), await IdAsync(data, "gran"));
        await SqlAsync(data, """
            CREATE FUNCTION home.other() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN UPDATE home.changing_people SET holder = gen_random_uuid(), until = now() + interval ''1 minute''; RETURN NULL; END';
            CREATE TRIGGER other AFTER INSERT ON home.merges FOR EACH ROW EXECUTE FUNCTION home.other()
            """);

        Assert.Contains("Someone is changing who's who", Said(await PostAsync(alex, "/people", "/people/merge", ("keep", keep), ("other", other))));
        Assert.Equal("2", await SqlAsync(data, $"SELECT count(*) FROM home.people WHERE id IN ('{keep}', '{other}')"));
        Assert.Equal(signsIn ? "0" : "1", await SqlAsync(data, "SELECT count(*) FROM home.merges"));
        if (signsIn) Assert.Equal("gran", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{other}'"));

        await SqlAsync(data, "DROP TRIGGER other ON home.merges; UPDATE home.changing_people SET holder = NULL, until = NULL");
        Assert.DoesNotContain("error=", await PostAsync(alex, "/people", "/people/merge", ("keep", keep), ("other", other)));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.people WHERE id = '{other}'"));
    }

    /// <summary>Someone added for a sign-in stays when a part has something of theirs: that's for an adult to look at.</summary>
    [Fact]
    public async Task Someone_new_who_was_somebody_here_stays_while_anything_is_theirs()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        await PostAsync(await foyer.SignInAsync("sam jones"), "/who", "/who", ("person", ""), ("to", "/"));
        var made = await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'sam jones'");
        await PayerAsync(data, "p1", "Sam", made);
        Assert.DoesNotContain("error=", await PostAsync(alex, "/people/" + made, "/people/sign-in/move", ("id", made), ("to", sam)));
        Assert.Equal("sam jones", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{sam}'"));
        Assert.Equal("1", await SqlAsync(data, $"SELECT count(*) FROM home.people WHERE id = '{made}'"));
        Assert.Equal(made, await SqlAsync(data, "SELECT person_id FROM beta.payers"));
    }

    /// <summary>The sign-in has moved by then, so whoever asked isn't told that it failed.</summary>
    [Fact]
    public async Task A_sign_in_moves_though_the_database_fails_to_remove_the_empty_one()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        await PostAsync(await foyer.SignInAsync("sam jones"), "/who", "/who", ("person", ""), ("to", "/"));
        var made = await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'sam jones'");
        await SqlAsync(data, "CREATE FUNCTION home.no() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''too long'' USING ERRCODE = ''57014''; END'; CREATE TRIGGER no BEFORE DELETE ON home.people FOR EACH ROW EXECUTE FUNCTION home.no()");
        Assert.Equal("/people/" + sam, await PostAsync(alex, "/people/" + made, "/people/sign-in/move", ("id", made), ("to", sam)));
        Assert.Equal("sam jones", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{sam}'"));
        Assert.Equal("1", await SqlAsync(data, $"SELECT count(*) FROM home.people WHERE id = '{made}'"));
    }

    /// <summary>A phone that loses its connection once something has moved doesn't leave two half one.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Begun_its_seen_through_though_whoever_asked_has_gone(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        await AddAsync(alex, "Gran", 1);
        await AddAsync(alex, "Granny", 1);
        var (keep, other) = (await IdAsync(data, "Gran"), await IdAsync(data, "Granny"));
        await PayerAsync(data, "p1", "Granny", other);
        await SqlAsync(data, "CREATE FUNCTION beta.slow() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN PERFORM pg_sleep(3); RETURN NEW; END'; CREATE TRIGGER slow BEFORE UPDATE ON beta.payers FOR EACH ROW EXECUTE FUNCTION beta.slow()");

        var token = await TokenAsync(alex, "/people");
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var asking = alex.PostAsync("/people/merge", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("keep", keep), new("other", other)]), gone.Token);
        // Once it's noted, something is moving.
        for (var i = 0; i < 100 && await SqlAsync(data, "SELECT count(*) FROM home.merges") == "0"; i++) await Task.Delay(50, Ct);
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        for (var i = 0; i < 100 && await IdAsync(data, "Granny") != ""; i++) await Task.Delay(100, Ct);
        Assert.Equal("", await IdAsync(data, "Granny"));
        Assert.Equal(keep, await SqlAsync(data, "SELECT person_id FROM beta.payers"));
    }

    /// <summary>Refused as the sign-in was about to move, nothing moved, so nothing is noted.</summary>
    [Fact]
    public async Task One_thats_refused_leaves_no_note()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        await AddAsync(alex, "Baby", 1, never: true);
        await foyer.SignInAsync("gran");
        Assert.Contains("won't be signing in", Said(await PostAsync(alex, "/people", "/people/merge", ("keep", await IdAsync(data, "Baby")), ("other", await IdAsync(data, "gran")))));
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.merges"));
        var page = await alex.GetStringAsync("/people/same", Ct);
        Assert.DoesNotContain("only half", page);
        Assert.Contains("and in Beta.", page);
        Assert.Contains("Alpha stays as it is", page);
    }

    /// <summary>Either way round, nothing moves until another adult has said yes to both names. "No" leaves everything as it was.</summary>
    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, false)]
    public async Task Making_oneself_one_with_somebody_waits_for_another_adult(bool keepMe, bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        var gran = await foyer.SignInAsync("gran");
        await SayAsync(alex, await IdAsync(data, "gran"), "beta", true);
        await AddAsync(alex, "Samantha", 1);
        await SayAsync(alex, await IdAsync(data, "Samantha"), "alpha.menu", false);
        var (me, samantha) = (await IdAsync(data, "gran"), await IdAsync(data, "Samantha"));
        await PayerAsync(data, "p1", "Samantha", samantha);
        var (keep, other) = keepMe ? (me, samantha) : (samantha, me);
        Task<string> AsItIsAsync() => SqlAsync(data, """
            SELECT (SELECT string_agg(id || name || coalesce(subject, ''), ',' ORDER BY id) FROM home.people) || (SELECT string_agg(person_id || what || allowed, ',' ORDER BY person_id, what) FROM home.person_access)
                || (SELECT string_agg(person_id || subject || unconfirmed, ',' ORDER BY person_id) FROM home.sign_ins) || (SELECT person_id FROM beta.payers)
            """);
        var before = await AsItIsAsync();
        Task<string> AskAsync() => PostAsync(gran, "/people", "/people/merge", ("keep", keep), ("other", other));
        Task<string> RequestAsync() => SqlAsync(data, "SELECT id FROM home.merge_requests");

        Assert.Equal("/people/same?done=waits", await AskAsync());
        Assert.Equal(before, await AsItIsAsync());
        var question = keepMe ? "Are gran and Samantha the same person?" : "Are Samantha and gran the same person?";
        Assert.Contains(question, await alex.GetStringAsync("/attention", Ct));
        Assert.Contains("waiting", await alex.GetStringAsync("/attention/count", Ct));
        // Not theirs to answer, however they ask it.
        Assert.DoesNotContain(question, await gran.GetStringAsync("/attention", Ct));
        Assert.Contains("wait for another adult", await gran.GetStringAsync("/people/same", Ct));
        Assert.Contains("Another adult has to say so", Said(await PostAsync(gran, "/people", "/people/merge/approve", ("id", await RequestAsync()))));
        Assert.Equal("/people/same?done=waits", await AskAsync());
        Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.merge_requests"));
        Assert.Equal(before, await AsItIsAsync());

        Assert.Equal("/attention", await PostAsync(alex, "/attention", "/people/merge/drop", ("id", await RequestAsync()), ("from", "attention")));
        Assert.Equal(before, await AsItIsAsync());
        Assert.DoesNotContain(question, await alex.GetStringAsync("/attention", Ct));

        await AskAsync();
        var agreed = await RequestAsync();
        // Pressed twice, it's done.
        for (var i = 0; i < 2; i++) Assert.Equal("/attention", await PostAsync(alex, "/people", "/people/merge/approve", ("id", agreed)));
        Assert.Equal(keep + " false", await SqlAsync(data, "SELECT person_id || ' ' || unconfirmed FROM home.sign_ins WHERE subject = 'gran'"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.people WHERE id = '{other}'"));
        Assert.Equal(keep, await SqlAsync(data, "SELECT person_id FROM beta.payers"));
        Assert.Equal("false", await SqlAsync(data, $"SELECT allowed::text FROM home.person_access WHERE person_id = '{keep}' AND what = 'alpha.menu'"));
        Assert.Equal("", await RequestAsync());
    }

    /// <summary>
    /// Merging two others needs nobody, so one could step aside, merge somebody into their old entry, and come back to it. Whoever is asked "Is this Pat?" is
    /// told what else comes with it, and that it's the same person who did it.
    /// </summary>
    [Fact]
    public async Task Coming_back_to_a_place_says_who_was_merged_into_it_meanwhile()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        var pat = await foyer.SignInAsync("pat");
        foreach (var name in new[] { "Sam", "Robin" }) await AddAsync(alex, name, 1);
        var (old, sam, robin) = (await IdAsync(data, "pat"), await IdAsync(data, "Sam"), await IdAsync(data, "Robin"));
        // Robin became Sam before Sam became Pat: that comes along.
        Assert.Equal("/people/same?done=merged", await PostAsync(alex, "/people", "/people/merge", ("keep", sam), ("other", robin)));
        await PostAsync(pat, "/people", "/people/sign-in/move", ("id", old), ("to", "new"));
        Assert.Equal("/people/same?done=merged", await PostAsync(pat, "/people", "/people/merge", ("keep", old), ("other", sam)));
        await PostAsync(pat, "/people", "/people/sign-in/move", ("id", await SqlAsync(data, "SELECT id FROM home.people WHERE subject = 'pat'")), ("to", old));

        var look = WebUtility.HtmlDecode(await alex.GetStringAsync("/attention", Ct));
        Assert.Contains("Is this pat?", look);
        var (theirs, others) = (look.IndexOf("Whoever is asking did this themselves: Sam was made the same person as pat by pat 2 on", StringComparison.Ordinal), look.IndexOf("Robin was made the same person as pat by alex on", StringComparison.Ordinal));
        Assert.InRange(theirs, 0, others);
        Assert.InRange(others, theirs, look.IndexOf("says they're pat", StringComparison.Ordinal));
        Assert.Contains("Saying yes gives them all of these histories.", look);
        // For whoever is asked, and nobody else.
        Assert.DoesNotContain("the same person as", await pat.GetStringAsync("/people", Ct));
    }

    /// <summary>The only adult is told it waits. The one the server's settings name needs nobody.</summary>
    [Fact]
    public async Task With_no_other_adult_it_says_so_and_waits()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var gran = await foyer.SignInAsync("gran");
        await AddAsync(gran, "Granny", 1);
        var (me, granny) = (await IdAsync(data, "gran"), await IdAsync(data, "Granny"));
        Assert.Equal("/people/same?done=waits", await PostAsync(gran, "/people", "/people/merge", ("keep", me), ("other", granny)));
        Assert.Contains("isn't another adult here yet", WebUtility.HtmlDecode(await gran.GetStringAsync("/people/same", Ct)));
        Assert.Equal(granny, await IdAsync(data, "Granny"));
        Assert.Equal("/people/same", await PostAsync(gran, "/people", "/people/merge/drop", ("id", await SqlAsync(data, "SELECT id FROM home.merge_requests"))));

        // Alex says who they are first, so that they aren't asked whether they're Granny.
        var alex = await foyer.SignInAsync("alex");
        await PostAsync(alex, "/who", "/who", ("person", ""), ("to", "/"));
        // Someone new who could have been somebody here: confirmed like anybody, and by themselves, as the server's settings name them.
        await PostAsync(alex, "/people", "/people/sign-in/confirm", ("id", await IdAsync(data, "alex")));
        Assert.Equal("/people/same?done=merged", await PostAsync(alex, "/people", "/people/merge", ("keep", await IdAsync(data, "alex")), ("other", granny)));
        Assert.Equal("", await IdAsync(data, "Granny"));
    }

    [Fact]
    public async Task Someone_nobody_has_confirmed_is_confirmed_before_theyre_made_one_with_anyone()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        await AddAsync(alex, "Samuel", 1);
        var (sam, samuel) = (await IdAsync(data, "Sam"), await IdAsync(data, "Samuel"));
        var browser = await foyer.SignInAsync("someone");
        await PostAsync(browser, "/who", "/who", ("person", sam), ("to", "/"));
        foreach (var (keep, other) in new[] { (sam, samuel), (samuel, sam) }) Assert.Contains("Nobody has confirmed yet that it's Sam", Said(await PostAsync(alex, "/people", "/people/merge", ("keep", keep), ("other", other))));
        Assert.Equal(samuel, await IdAsync(data, "Samuel"));
    }

    /// <summary>Asked for at once, both ways round and with one of them removed as well, one is left and nothing's lost.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Changes_at_once_lose_nothing(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        var token = await TokenAsync(alex, "/people");
        for (var round = 0; round < 5; round++)
        {
            await AddAsync(alex, "Sam", 1);
            await AddAsync(alex, "Pat", 1);
            var (sam, pat) = (await IdAsync(data, "Sam"), await IdAsync(data, "Pat"));
            await SqlAsync(data, "DELETE FROM beta.payers");
            await PayerAsync(data, "p1", "Sam", sam);
            Task<HttpResponseMessage> SendAsync(string to, params (string, string)[] fields) =>
                alex.PostAsync(to, new FormUrlEncodedContent([new("__RequestVerificationToken", token), .. fields.Select(f => KeyValuePair.Create(f.Item1, f.Item2))]), Ct);
            await Task.WhenAll(SendAsync("/people/merge", ("keep", pat), ("other", sam)), SendAsync("/people/merge", ("keep", sam), ("other", pat)), SendAsync("/people/remove", ("id", pat)), SendAsync("/people/remove", ("id", sam)));
            Assert.Equal("1", await SqlAsync(data, $"SELECT count(*) FROM home.people p JOIN beta.payers b ON b.person_id = p.id WHERE p.id IN ('{sam}', '{pat}')"));
            await SqlAsync(data, $"DELETE FROM beta.payers; DELETE FROM home.people WHERE id IN ('{sam}', '{pat}')");
        }
    }

    /// <summary>A slow change makes others wait, and tells them if it's long. Signing in doesn't wait at all.</summary>
    [Fact]
    public async Task A_change_going_on_holds_up_others_and_not_signing_in()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        await using (await foyer.Front.Services.GetRequiredService<ChangingPeople>().BeginAsync(Ct))
        {
            await foyer.SignInAsync("alex").WaitAsync(TimeSpan.FromSeconds(4), Ct);
            Assert.Contains("Someone is changing who's who", Said(await PostAsync(alex, "/people", "/people/remove", ("id", sam))));
        }

        Assert.Equal("/people", await PostAsync(alex, "/people", "/people/remove", ("id", sam)));
    }

    /// <summary>What a closed part has of someone isn't shown to another by an adult who can't see it themselves.</summary>
    [Fact]
    public async Task One_outside_a_closed_part_cant_make_two_one_when_it_has_something()
    {
        await using var foyer = await StartAsync(services, split: false);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        await foyer.SignInAsync("alex");
        var gran = await foyer.SignInAsync("gran");
        await AddAsync(gran, "Sam", 1);
        await AddAsync(gran, "Samuel", 1);
        await PayerAsync(data, "p1", "Samuel", await IdAsync(data, "Samuel"));
        Assert.Contains("Only an adult who's in Beta", Said(await PostAsync(gran, "/people", "/people/merge", ("keep", await IdAsync(data, "Sam")), ("other", await IdAsync(data, "Samuel")))));
        Assert.NotEqual("", await IdAsync(data, "Samuel"));
    }

    [Theory, MemberData(nameof(Both))]
    public async Task An_adult_says_who_a_parts_own_people_are(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await SayAsync(alex, await IdAsync(data, "alex"), "beta", true);
        var gran = await foyer.SignInAsync("gran");
        await AddAsync(alex, "Sam", 1);
        var sam = await IdAsync(data, "Sam");
        await PayerAsync(data, "p1", "sam");
        await PayerAsync(data, "p2", "Zed");
        await Arrangement.SettleAsync();

        // The same name is pointed out, and never chosen for them.
        var page = await alex.GetStringAsync("/people/same", Ct);
        Assert.Contains("Sam (the same name)", page);
        Assert.DoesNotContain("selected", page);
        // Beta's names are for those in it.
        Assert.DoesNotContain("Zed", await gran.GetStringAsync("/people/same", Ct));
        Task<string> LinkAsync(HttpClient who, string id, string person) => PostAsync(who, "/people", "/people/link", ("part", "beta"), ("id", id), ("person", person));
        await gran.PostAsync("/people/link", new FormUrlEncodedContent([new("__RequestVerificationToken", await TokenAsync(gran, "/people")), new("part", "beta"), new("id", "p1"), new("person", sam)]), Ct);
        Assert.Equal("", await SqlAsync(data, "SELECT person_id FROM beta.payers WHERE id = 'p1'"));

        Assert.Equal("/people/same?done=linked", await LinkAsync(alex, "p1", sam));
        Assert.Equal(sam, await SqlAsync(data, "SELECT person_id FROM beta.payers WHERE id = 'p1'"));
        Assert.Contains("error=", await LinkAsync(alex, "p2", sam));
        Assert.Equal("", await SqlAsync(data, "SELECT person_id FROM beta.payers WHERE id = 'p2'"));
        Assert.Contains("error=", await LinkAsync(alex, "p1", await IdAsync(data, "gran")));
    }

    /// <summary>One whom nobody has confirmed answers for nobody: not by the methods' policy, and not once past it either.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task Someone_nobody_has_confirmed_neither_merges_nor_answers(bool split)
    {
        await using var foyer = await StartAsync(services, split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        var gran = await foyer.SignInAsync("gran");
        var pat = await foyer.SignInAsync("pat");
        foreach (var name in new[] { "Granny", "Sam", "Robin", "Kit" }) await AddAsync(alex, name, 1);
        var was = await PersonAsync(foyer, "pat");
        await PostAsync(pat, "/people/" + was.Id, "/people/sign-in/move", ("id", was.Id.ToString()), ("to", await IdAsync(data, "Sam")));
        await PostAsync(gran, "/people", "/people/merge", ("keep", await IdAsync(data, "gran")), ("other", await IdAsync(data, "Granny")));
        var (asked, robin, kit) = (await SqlAsync(data, "SELECT id FROM home.merge_requests"), Guid.Parse(await IdAsync(data, "Robin")), Guid.Parse(await IdAsync(data, "Kit")));
        Assert.NotEqual("", asked);

        foreach (var me in new[] { was, await PersonAsync(foyer, "Sam") })
        {
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<Merging>().ApproveAsync(Guid.Parse(asked), me, user, Ct));
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<Merging>().MergeAsync(robin, kit, me, user, Ct));
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<Merging>().DropAsync(Guid.Parse(asked), me, user, Ct));
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<Merging>().RemoveAsync(robin, me, user, Ct));
            await RefusedAsync(foyer, (s, user) => s.GetRequiredService<Merging>().LinkAsync("alpha", "p1", robin, me, user, Ct));
        }

        foreach (var (to, fields) in new[] { ("/people/merge", new[] { ("keep", robin.ToString()), ("other", kit.ToString()) }), ("/people/merge/approve", [("id", asked)]), ("/people/merge/drop", [("id", asked)]) })
        {
            Assert.Contains("/denied", await PostAsync(pat, "/people", to, fields));
        }

        Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.merge_requests"));
        Assert.Equal("3", await SqlAsync(data, "SELECT count(*) FROM home.people WHERE name IN ('Granny', 'Robin', 'Kit')"));
        // Whoever asked may take it back.
        await PostAsync(gran, "/people", "/people/merge/drop", ("id", asked));
        Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.merge_requests"));
    }

    /// <summary>
    /// What they've been told and what's on their list, whole: whatever else is kept with it by then, such as that quiet hours held it back, or they'd never hear there was something.
    /// </summary>
    [Fact]
    public async Task What_someone_was_told_and_is_yet_to_be_goes_with_them()
    {
        // Without the round that tells people what quiet hours held back: it isn't quiet, so it may be there first.
        await using var foyer = await Arrangement.StartAsync(services, split: false, null, () => [new StandIns.Alpha(), new StandIns.Beta()], s =>
        {
            foreach (var own in s.Where(d => d.ImplementationType == typeof(Foyer.Host.Due.DueLoop)).ToList()) s.Remove(own);
        }, "--Home:FirstIn=alex");
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await foyer.SignInAsync("gran");
        await AddAsync(alex, "Granny", 1);
        // The one who signs in goes, and the entry that was here before is kept.
        var (keep, other) = (await IdAsync(data, "Granny"), await IdAsync(data, "gran"));
        await SqlAsync(data, $"""
            INSERT INTO home.notices (id, person_id, part, kind, tag, item, about, words, at, until) VALUES (gen_random_uuid(), '{other}', 'alpha', 'dinner', 'soup', 'i1', 'soup', '', now(), now() + interval '1 day');
            INSERT INTO home.notifications_sent (person_id, kind, about, due_at, sent_at) VALUES ('{other}', 'alpha.dinner', 'soup', now(), now()), ('{other}', 'alpha.dinner', 'bread', now(), now());
            DO $$ BEGIN
                IF EXISTS (SELECT FROM information_schema.columns WHERE table_schema = 'home' AND table_name = 'notifications_sent' AND column_name = 'held') THEN
                    UPDATE home.notifications_sent SET held = true, item = CASE about WHEN 'soup' THEN 'i1' END;
                END IF;
            END $$
            """);
        Task<string> OfAsync(string person) => SqlAsync(data, $"""
            SELECT string_agg(said, E'\n' ORDER BY said) FROM (SELECT (to_jsonb(n) - 'person_id')::text AS said FROM home.notices n WHERE person_id = '{person}'
                UNION ALL SELECT (to_jsonb(n) - 'person_id')::text FROM home.notifications_sent n WHERE person_id = '{person}') t
            """);
        var told = await OfAsync(other);
        Assert.Equal(3, told.Split('\n').Length);

        Assert.Equal("/people/same?done=merged", await PostAsync(alex, "/people", "/people/merge", ("keep", keep), ("other", other)));

        Assert.Equal(told, await OfAsync(keep));
        Assert.Equal("", await OfAsync(other));
    }

    /// <summary>What someone chose, and what was chosen for them as one of a part's children, is the kept one's: where both chose, the kept one's holds.</summary>
    [Theory, MemberData(nameof(Both))]
    public async Task What_two_had_chosen_is_one_persons_everywhere(bool split)
    {
        await using var foyer = await WithChoresAsync(split);
        await using var data = NpgsqlDataSource.Create(foyer.Database);
        var alex = await foyer.SignInAsync("alex");
        await foyer.SignInAsync("gran");
        await AddAsync(alex, "Granny", 1);
        var (me, keep, other) = (Guid.Parse(await IdAsync(data, "alex")), Guid.Parse(await IdAsync(data, "gran")), Guid.Parse(await IdAsync(data, "Granny")));
        var (adult, writer) = (new Asker(Standing.Adult, Runs: true, IsAssistant: false, new HashSet<string>(), me), foyer.Front.Services.GetRequiredService<HouseholdSettings>());
        await writer.WriteAsync([SettingChange.Value("home.time_zone", From.Person, "Asia/Tokyo", keep), SettingChange.Value(ChoresPart.Rota, From.Subject, "false", subject: other.ToString())], adult with { Id = keep }, Ct);
        await writer.WriteAsync([SettingChange.Value("alpha.seats", From.Household, "6"), SettingChange.Value("home.time_zone", From.Person, "Australia/Perth", other), SettingChange.Value("alpha.dinner.at", From.Person, "18:30", other)], adult with { Id = other }, Ct);
        var version = long.Parse(await SqlAsync(data, "SELECT version FROM home.settings_version"), System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal("/people/same?done=merged", await PostAsync(alex, "/people", "/people/merge", ("keep", keep.ToString()), ("other", other.ToString())));

        Assert.True(long.Parse(await SqlAsync(data, "SELECT version FROM home.settings_version"), System.Globalization.CultureInfo.InvariantCulture) > version);
        foreach (var part in new[] { "foyer", "alpha", "chores" })
        {
            var reader = foyer.Of(part).Services.GetRequiredService<SettingsReader>();
            Setting Of(string id) => foyer.Front.Services.GetRequiredService<ModuleSet>().Settings.Single(x => x.Setting.Id == id).Setting;
            for (var i = 0; i < 100 && reader.Work(Of("alpha.dinner.at"), Whom.Person("gran")).Value != "18:30"; i++) await Task.Delay(100, Ct);
            Assert.Equal(("Asia/Tokyo", "18:30", "false"), (reader.Work(Of("home.time_zone"), Whom.Person("gran")).Value, reader.Work(Of("alpha.dinner.at"), Whom.Person("gran")).Value, reader.Work(Of(ChoresPart.Rota), Whom.For(keep.ToString())).Value));
        }

        // Where the version before looks, too, or it would be taken for what that one was told.
        Assert.Equal("Asia/Tokyo", await SqlAsync(data, $"SELECT time_zone FROM home.people WHERE id = '{keep}'"));
        Assert.Equal("alpha.dinner 18:30:00", await SqlAsync(data, $"SELECT concat_ws(' ', kind, lead_time) FROM home.notification_choices WHERE person_id = '{keep}'"));
        Assert.Equal(keep.ToString(), await SqlAsync(data, "SELECT string_agg(subject, ',') FROM home.feature_choices"));
        // All of the history is there, and ends with what holds.
        Assert.Equal("Asia/Tokyo Australia/Perth", await SqlAsync(data, $"SELECT concat_ws(' ', value, value_before) FROM home.setting_changes WHERE person_id = '{keep}' AND setting = 'home.time_zone' ORDER BY id DESC LIMIT 1"));
        Assert.Equal("3", await SqlAsync(data, $"SELECT count(*) FROM home.setting_changes WHERE person_id = '{keep}' AND setting = 'home.time_zone'"));
        // Whoever changed the home's is still known.
        Assert.Equal(keep.ToString(), await SqlAsync(data, "SELECT changed_by FROM home.setting_values WHERE setting = 'alpha.seats' AND level = 4"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.setting_values WHERE value IS NOT NULL AND (person_id = '{other}' OR subject = '{other}')"));
        // Nothing is left with somebody who's gone, but for an empty row that tells the other containers so.
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.setting_values WHERE person_id = '{other}' OR changed_by = '{other}'"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.setting_changes WHERE person_id = '{other}' OR subject = '{other}' OR changed_by = '{other}'"));
    }
}
