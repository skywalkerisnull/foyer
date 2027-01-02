using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Foyer.Tests;

/// <summary>
/// A deploy as the household would have it: the version before and this one, each as it's published and with the real parts, one after the other on
/// one database. Forward, back a version, and forward again. Robin and Pat have no sign-in and are here on the way back: from step 3 on, the ADR says not to go back while anyone is
/// ("Going back a version"), as that version matches by first name. Nobody of theirs signs in there, so what's shown is only that no data is lost. Everyone in it is made up. Run by <c>scripts/rehearse-deploy.sh</c>, which builds both; no tier runs it, but for the tests of what it lets by.
/// </summary>
public sealed class DeployRehearsalTests(Services services)
{
    // As Entra gives them: a subject that says nothing of whose it is, and the id everyone has in the directory.
    private static readonly (string Subject, string Name, string Username, string ObjectId) Alex = Services.InEntra[0], Sam = Services.InEntra[1], Jo = Services.InEntra[2], AnotherAlex = Services.InEntra[3], NamedAsTheBaby = Services.InEntra[4];

    // The same address throughout, as a browser that stays signed in has.
    private readonly int port = Ports.Free();

    /// <summary>What servers write by themselves as they start: which parts are up, and that settings are to be read again.</summary>
    private static readonly string[] TheServersOwn = ["home.parts", "home.settings_version", "home.running_parts", "home.server_settings_version"];

    /// <summary>What someone sees of everything they have, in every part.</summary>
    private static readonly string[] Seen =
    [
        "/v1/people/me/access", "/v1/people/me/settings", "/v1/time-zone", "/v1/notification-preferences", "/mise/v1/recipes", "/mise/v1/pantry-items", "/prospera/v1/me", "/prospera/v1/people",
        "/prospera/v1/accounts", "/feeding/v1/baby", "/feeding/v1/nappies", "/potager/v1/beds", "/tablinum/v1/things", "/tablinum/v1/work",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <param name="named">How the server's files name the two from the deploy on, in Home:FirstIn and Foyer:RunBy. Before it, by username as today.</param>
    [Theory(Explicit = true), InlineData("usernames"), InlineData("oids"), InlineData("both")]
    public async Task Forward_back_a_version_and_forward_again(string named)
    {
        var usernames = $"{Alex.Username},{Sam.Username}";
        var oids = $"{Alex.ObjectId},{Sam.ObjectId}";
        var names = named switch { "usernames" => usernames, "oids" => oids, _ => usernames + "," + oids };
        var (before, after) = (Published("FOYER_BEFORE"), Published("FOYER_AFTER"));
        var database = await ItsOwnAsync();
        await using var data = NpgsqlDataSource.Create(database);
        var keys = Directory.CreateTempSubdirectory("foyer-rehearsal-");
        try
        {
            string alex, sam, robin;
            Dictionary<string, string> alexs, sams;
            Dictionary<string, List<string>> rows;
            // Signed in once, and never again: a tab left open across every switch. But for a version that keeps its session under another name (ADR-0020), once for each name.
            HttpClient open;

            // The version before, with a household that has been using it.
            await using (var old = await RunningAsync(before, database, keys.FullName, usernames))
            {
                (alex, sam) = (await old.SignInAsync(Alex), await old.SignInAsync(Sam));
                using var a = await old.ApiAsync(Alex);
                using var s = await old.ApiAsync(Sam);
                robin = Id(await SentAsync(a, HttpMethod.Post, "/v1/people", new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD" }));
                await old.LetInAsync(Alex, alex);
                open = await old.BrowserAsync(Sam);
                await UseEveryPartAsync(a, s, sam);
                // Alex opens Mise, where someone of their name from another sign-in provider is still. Sam hasn't opened it yet.
                await LeaveInMiseAsync(data);
                Assert.Equal(("Alex 2", Alex.Subject), await OpenMiseAsync(a, data));
                await SentAsync(a, HttpMethod.Put, "/v1/settings/mise.coles", new { value = "true" });
                await SentAsync(a, HttpMethod.Patch, "/v1/time-zone", new { chosen = "Australia/Perth" });
                await SentAsync(s, HttpMethod.Put, "/v1/people/me/settings/home.week_starts", new { value = "Sunday" });
                await TurnOverFirstNotificationAsync(s);
                await Arrangement.SettleAsync();
                (alexs, sams) = (await SeenAsync(a), await SeenAsync(s));
                Assert.Equal("true", await ColesAsync(a));
                // Not two empty households compared.
                foreach (var (path, has) in new[] { ("/mise/v1/recipes", "Laksa"), ("/mise/v1/pantry-items", "Rice"), ("/prospera/v1/accounts", "Everyday"), ("/feeding/v1/baby", "Wilhelmina"), ("/feeding/v1/nappies", "NAPPY_SIZE_SMALL"), ("/potager/v1/beds", "Back fence"), ("/tablinum/v1/things", "Dishwasher"), ("/tablinum/v1/work", "New filter"), ("/v1/time-zone", "Australia/Perth") })
                    Assert.Contains(has, alexs[path]);
                Assert.Contains("Sunday", sams["/v1/people/me/settings"]);
                Assert.NotEqual(alexs["/v1/notification-preferences"], sams["/v1/notification-preferences"]);
            }

            rows = await RowsAsync(data);
            var leftover = await SqlAsync(data, Leftover);
            Assert.NotEqual("", leftover);
            // From ADR-0014's step 1 on, a version keeps whose each sign-in is, by issuer and lasting id. Before that, it's filled in on the way forward.
            var kept = await SqlAsync(data, "SELECT to_regclass('home.sign_ins')::text") != "";
            await NobodyTwiceAsync(data, prospera: kept ? "0" : "not known yet");

            // Forward.
            await using (var now = await RunningAsync(after, database, keys.FullName, names))
            {
                await SameRowsAsync(data, rows);
                Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.households"));
                Assert.Equal("Alex:1,Robin:2,Sam:1", await PlacesAsync(data));
                Assert.Equal("Alex,Sam", await SqlAsync(data, $"SELECT string_agg(p.name, ',' ORDER BY p.name) FROM home.sign_ins s JOIN home.people p ON p.id = s.person_id AND p.subject = s.subject WHERE s.object_id IS {(kept ? "NOT NULL" : "NULL")} AND NOT s.unconfirmed"));
                await StillThemselvesAsync(now, data, alex, sam, alexs, sams, open);
                Assert.Equal("2", await SqlAsync(data, $"SELECT count(*) FROM home.sign_ins WHERE issuer = '{services.LikeEntra}' AND (person_id, object_id) IN (('{alex}', '{Alex.ObjectId}'), ('{sam}', '{Sam.ObjectId}'))"));
                await NobodyElseAsync(now, data, alex, sam, robin);

                // Sam opens Mise for the first time, and so does another Alex: each is someone new there.
                using (var first = await now.ApiAsync(Sam)) Assert.Equal(("Sam", Sam.Subject), await OpenMiseAsync(first, data));
                using (var first = await now.ApiAsync(AnotherAlex))
                {
                    // Numbered after what's taken in Mise, or after what Foyer calls them: that depends on the version.
                    var (name, subject) = await OpenMiseAsync(first, data);
                    Assert.Equal(AnotherAlex.Subject, subject);
                    Assert.DoesNotContain(name, new[] { "Alex", "Alex 2" });
                    Assert.Equal(Alex.Subject, await SqlAsync(data, "SELECT subject FROM mise.people WHERE name = 'Alex 2'"));
                }

                await OnlyInMiseAsync(data, leftover);

                // Something said while this version runs, for the one before to find.
                using var a = await now.ApiAsync(Alex);
                using var s = await now.ApiAsync(Sam);
                await SentAsync(s, HttpMethod.Patch, "/v1/time-zone", new { chosen = "Australia/Darwin" });
                await SentAsync(a, HttpMethod.Post, "/v1/people", new { name = "Pat", role = "HOUSEHOLD_ROLE_CHILD" });
                await SentAsync(a, HttpMethod.Post, "/mise/v1/recipes", new { title = "Dal", servings = 4 });
                await Arrangement.SettleAsync();
                (alexs, sams) = (await SeenAsync(a), await SeenAsync(s));
            }

            rows = await RowsAsync(data);
            await OnlyInMiseAsync(data, leftover);
            await NobodyTwiceAsync(data, prospera: "0");

            // Back a version, on the database as this one left it. They add a child, and Jo signs in for the first time.
            string jo;
            await using (var old = await RunningAsync(before, database, keys.FullName, names))
            {
                await SameRowsAsync(data, rows);
                await StillThemselvesAsync(old, data, alex, sam, alexs, sams, open, back: true);
                using (var still = await old.ApiAsync(Alex)) Assert.Equal("true", await ColesAsync(still));
                jo = await old.SignInAsync(Jo);
                using var a = await old.ApiAsync(Alex);
                using var s = await old.ApiAsync(Sam);
                await SentAsync(a, HttpMethod.Post, "/v1/people", new { name = "Kim", role = "HOUSEHOLD_ROLE_CHILD" });
                await SentAsync(a, HttpMethod.Patch, $"/v1/people/{jo}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true } });
                await SentAsync(a, HttpMethod.Put, "/v1/settings/mise.coles", new { value = "false" });
                await SentAsync(s, HttpMethod.Patch, "/v1/time-zone", new { chosen = "Asia/Tokyo" });
                await SentAsync(a, HttpMethod.Post, "/mise/v1/recipes", new { title = "Pho", servings = 4 });
                await Arrangement.SettleAsync();
                // A record that doesn't say whose it is, from a version that hasn't what this one took away.
                await SentAsync(s, HttpMethod.Post, "/feeding/v1/nappies", new { time = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), wet = "NAPPY_SIZE_LARGE" });
                await SentAsync(a, HttpMethod.Post, "/feeding/v1/medicines", new { name = "Given while back", intervalHours = 4, active = true });
                (alexs, sams) = (await SeenAsync(a), await SeenAsync(s));
                Assert.Contains("NAPPY_SIZE_LARGE", sams["/feeding/v1/nappies"]);
                Assert.Contains("Asia/Tokyo", sams["/v1/time-zone"]);
                Assert.Equal("false", await ColesAsync(a));
                Assert.Equal(kept ? "1" : "0", await SqlAsync(data, $"SELECT count(*) FROM home.sign_ins WHERE person_id = '{jo}'"));
            }

            rows = await RowsAsync(data);

            // Forward again: whoever came meanwhile is filled in, once, and what was said there is in use.
            await using (var now = await RunningAsync(after, database, keys.FullName, names))
            {
                await SameRowsAsync(data, rows);
                Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.households"));
                Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.people p WHERE (SELECT count(*) FROM home.memberships m WHERE m.person_id = p.id) <> 1 OR (SELECT count(*) FROM home.sign_ins s WHERE s.person_id = p.id AND s.subject = p.subject) <> (p.subject IS NOT NULL)::int"));
                Assert.Equal("Alex:1,Alex 2:1,Jo:1,Kim:2,Pat:2,Robin:2,Sam:1,Wilhelmina:1", await PlacesAsync(data));
                await StillThemselvesAsync(now, data, alex, sam, alexs, sams, open);
                Assert.Equal(jo, await now.SignInAsync(Jo));
                Assert.Equal($"{services.LikeEntra} {Jo.ObjectId}", await SqlAsync(data, $"SELECT issuer || ' ' || object_id FROM home.sign_ins WHERE person_id = '{jo}'"));
                Assert.Equal("true", await SqlAsync(data, $"SELECT allowed::text FROM home.person_access WHERE person_id = '{jo}' AND what = 'prospera'"));
                using var a = await now.ApiAsync(Alex);
                Assert.Equal("false", await ColesAsync(a));
                Assert.Equal("8", await SqlAsync(data, "SELECT count(*) FROM home.people"));
                using var j = await now.ApiAsync(Jo);
                Assert.Equal(("Jo", Jo.Subject), await OpenMiseAsync(j, data));
                await OnlyInMiseAsync(data, leftover);
            }
        }
        finally
        {
            keys.Delete(true);
        }
    }

    /// <summary>A username typed at the mock provider Mise once signed in with. Foyer has never seen it.</summary>
    private const string TypedOnce = "alex t 1", Leftover = $"SELECT to_jsonb(p)::text FROM mise.people p WHERE subject = '{TypedOnce}'";

    /// <summary>Someone in Mise's copy whom only the mock provider knew, there before anyone else and with Alex's first name. Anyone may still be linked to them by name, if nobody was.</summary>
    private static Task<string> LeaveInMiseAsync(NpgsqlDataSource data) => SqlAsync(data, $"""
        INSERT INTO mise.people (id, name, name_key, role, portion, allergies, dislikes, avatar_colour, subject, subject_name, claimable_by_name, created_at, updated_at)
        VALUES (gen_random_uuid(), 'Alex', 'alex', 1, 1, ARRAY['peanuts'], ARRAY[]::text[], 1, '{TypedOnce}', '{TypedOnce}', true, now() - interval '9 days', now() - interval '9 days')
        """);

    /// <summary>What Mise calls whoever opens it, and by which subject it knows them.</summary>
    private static async Task<(string Name, string Subject)> OpenMiseAsync(HttpClient who, NpgsqlDataSource data)
    {
        var me = await SentAsync(who, HttpMethod.Post, "/mise/v1/people:claim", new { });
        return (me.GetProperty("name").GetString()!, await SqlAsync(data, $"SELECT subject FROM mise.people WHERE id = '{Id(me)}'"));
    }

    /// <summary>The one left in Mise is there as they were, nobody has become them, and Foyer knows nothing of them.</summary>
    private static async Task OnlyInMiseAsync(NpgsqlDataSource data, string leftover)
    {
        // All they had is the same. A newer version may have a column more, and says there that they're nobody Foyer knows.
        Assert.Equal("true", await SqlAsync(data, $"SELECT (to_jsonb(p) @> '{leftover.Replace("'", "''", StringComparison.Ordinal)}'::jsonb AND to_jsonb(p) ->> 'person_id' IS NULL)::text FROM mise.people p WHERE subject = '{TypedOnce}'"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT (SELECT count(*) FROM home.people WHERE subject = '{TypedOnce}') + (SELECT count(*) FROM home.sign_ins WHERE subject = '{TypedOnce}')"));
        Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.people h JOIN mise.people m ON m.id = h.id WHERE m.subject = '{TypedOnce}'"));
    }

    /// <summary>Alex, who's in Prospera, lets Sam in too, and something is written in each part.</summary>
    private static async Task UseEveryPartAsync(HttpClient a, HttpClient s, string sam)
    {
        await SentAsync(a, HttpMethod.Patch, $"/v1/people/{sam}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true, ["mise.freezer"] = false } });
        await Arrangement.SettleAsync();

        var recipe = Id(await SentAsync(a, HttpMethod.Post, "/mise/v1/recipes", new { title = "Laksa", servings = 4 }));
        await SentAsync(s, HttpMethod.Post, "/mise/v1/meal-entries", new { date = "2026-12-30", slot = "MEAL_SLOT_DINNER", recipeId = recipe });
        await SentAsync(s, HttpMethod.Post, "/mise/v1/pantry-items", new { name = "Rice", location = "PANTRY_LOCATION_PANTRY" });

        var mine = Id(await SentAsync(a, HttpMethod.Post, "/prospera/v1/me:link", new { newDisplayName = "Alex" }));
        var theirs = Id(await SentAsync(s, HttpMethod.Post, "/prospera/v1/me:link", new { newDisplayName = "Sam" }));
        await SentAsync(a, HttpMethod.Post, "/prospera/v1/accounts", new
        {
            name = "Everyday", kind = "ACCOUNT_KIND_TRANSACTION", openingDate = new { year = 2026, month = 1, day = 1 }, openingBalanceCents = "100000",
            owners = new[] { new { personId = mine, basisPoints = 5000 }, new { personId = theirs, basisPoints = 5000 } },
        });

        await SentAsync(a, HttpMethod.Put, "/feeding/v1/baby", new { name = "Wilhelmina", birthDate = "2026-08-01" });
        await SentAsync(s, HttpMethod.Post, "/feeding/v1/nappies", new { time = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), wet = "NAPPY_SIZE_SMALL" });
        // One that's given and one that isn't, for GivenAsBeforeAsync to tell apart.
        await SentAsync(a, HttpMethod.Post, "/feeding/v1/medicines", new { name = "Given", intervalHours = 4, active = true });
        await SentAsync(a, HttpMethod.Post, "/feeding/v1/medicines", new { name = "Stopped", intervalHours = 4, active = false });

        await SentAsync(s, HttpMethod.Post, "/potager/v1/beds", new { name = "Back fence" });

        var thing = Id(await SentAsync(a, HttpMethod.Post, "/tablinum/v1/things", new { name = "Dishwasher" }));
        await SentAsync(s, HttpMethod.Post, "/tablinum/v1/work", new { thingId = thing, what = "New filter" });
    }

    private static async Task TurnOverFirstNotificationAsync(HttpClient who)
    {
        using var kinds = JsonDocument.Parse(await who.GetStringAsync("/v1/notification-preferences", Ct));
        var first = kinds.RootElement.GetProperty("kinds")[0];
        await SentAsync(who, HttpMethod.Post, "/v1/notification-preferences", new { kinds = new[] { new { kind = first.GetProperty("kind").GetString(), enabled = !first.GetProperty("enabled").GetBoolean() } } });
    }

    /// <summary>They see what they saw, and at their next sign-in are the same two people with the same things allowed.</summary>
    private static async Task StillThemselvesAsync(Running foyer, NpgsqlDataSource data, string alex, string sam, Dictionary<string, string> alexs, Dictionary<string, string> sams, HttpClient open, bool back = false)
    {
        using (var first = await open.GetAsync("/", Ct))
        {
            if (first.StatusCode == HttpStatusCode.Redirect)
            {
                var had = string.Join("; ", first.RequestMessage!.Headers.GetValues("Cookie")).Split("; ").Select(c => c.Split('=')[0]);
                Assert.DoesNotContain(await foyer.SignInOnAsync(open, Sam), had);
            }
        }

        Assert.Contains("aria-label=\"Sam: your menu\"", await open.GetStringAsync("/", Ct));
        Assert.Contains("Everyday", await open.GetStringAsync("/prospera/accounts", Ct));
        const string Given = "SELECT string_agg(person_id || what || allowed, ';' ORDER BY person_id, what) FROM home.person_access";
        var (people, given) = (await SqlAsync(data, "SELECT count(*) FROM home.people"), await SqlAsync(data, Given));
        // Before signing in again, and after.
        for (var i = 0; i < 2; i++)
        {
            foreach (var (who, id, saw) in new[] { (Alex, alex, alexs), (Sam, sam, sams) })
            {
                using var api = await foyer.ApiAsync(who);
                Assert.Equal(id, await MeAsync(api));
                var sees = await SeenAsync(api);
                foreach (var path in Seen) SeesTheSame(path, saw[path], sees[path], back);
                if (i == 0) Assert.Equal(id, await foyer.SignInAsync(who));
            }
        }

        // In Prospera both of them, and still named by the server's files wherever this version can read the way they're written.
        foreach (var who in new[] { Alex, Sam })
        {
            using var browser = await foyer.BrowserAsync(who);
            using var api = await foyer.ApiAsync(who);
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/prospera/v1/accounts", Ct)).StatusCode);
            Assert.Equal(foyer.KnowsBy.Contains("@", StringComparison.Ordinal) || foyer.ReadsIds, (await browser.GetAsync("/running", Ct)).StatusCode == HttpStatusCode.OK);
        }

        Assert.Equal(people, await SqlAsync(data, "SELECT count(*) FROM home.people"));
        Assert.Equal(given, await SqlAsync(data, Given));
    }

    /// <summary>Settings, permissions and kinds of notification, which one version may have more of. Never anything a person has recorded: one of those gone is what this is for.</summary>
    private static bool Grows(string path) => path is TheirSettings or TheirAccess or "/v1/notification-preferences";

    /// <param name="back">Whether what's seen now is by the version before.</param>
    private static void SeesTheSame(string path, string saw, string sees, bool back)
    {
        if (path == TheirSettings)
        {
            // One version's words for a setting may be another's. What can be chosen may not go: whatever the version before offers, this one does.
            var (older, newer) = (Offered(back ? sees : saw), Offered(back ? saw : sees));
            foreach (var (id, choices) in older) if (newer.TryGetValue(id, out var still)) Assert.True(choices.All(still.Contains), $"{path} {id} lost a choice: {string.Join(", ", choices.Except(still))}");
            (saw, sees) = (LessWords(saw), LessWords(sees));
        }

        // So may its words for what can be allowed. What it is, and whether it's allowed, stay.
        if (path == TheirAccess) (saw, sees) = (LessSaid(saw), LessSaid(sees));

        // Who each of Prospera's people is in Foyer is written beside them as a version that knows of it starts, and as they next open it. The row's version moves with that, and nothing else of it does.
        if (path is "/prospera/v1/me" or "/prospera/v1/people") (saw, sees) = (LessVersion(saw), LessVersion(sees));

        Assert.Equal(path + " " + InBoth(saw, sees, Grows(path)), path + " " + InBoth(sees, saw, Grows(path)));
    }

    private static string LessVersion(string people) => System.Text.RegularExpressions.Regex.Replace(people, "\"version\": ?[0-9]+", "\"version\":0");

    private const string TheirSettings = "/v1/people/me/settings", TheirAccess = "/v1/people/me/access";

    private static string LessSaid(string access)
    {
        static void Less(JsonNode? of)
        {
            if (of is JsonObject o)
            {
                foreach (var words in (string[])["title", "description"]) o.Remove(words);
                foreach (var (_, value) in o) Less(value);
            }
            else if (of is JsonArray all) foreach (var one in all) Less(one);
        }

        var all = JsonNode.Parse(access)!;
        Less(all);
        return all.ToJsonString();
    }

    private static Dictionary<string, HashSet<string>> Offered(string settings) =>
        JsonNode.Parse(settings)!["settings"]!.AsArray().ToDictionary(s => (string)s!["id"]!, s => (s!["choices"]?.AsArray() ?? []).Select(c => (string?)c!["value"] ?? "").ToHashSet(StringComparer.Ordinal));

    private static string LessWords(string settings)
    {
        var all = JsonNode.Parse(settings)!;
        foreach (var setting in all["settings"]!.AsArray()) foreach (var words in (string[])["title", "description", "group", "choices"]) setting!.AsObject().Remove(words);
        foreach (var hidden in all["hidden"]?.AsArray() ?? []) hidden!.AsObject().Remove("title");
        return all.ToJsonString();
    }

    [Theory]
    [InlineData("\"Sound\"", "\"How loud timers sound\"", true), InlineData("\"Quiet\"", "\"Softly\"", true), InlineData("\"Cooking\"", "\"Timers\"", true), InlineData("\"All of it\"", "\"More of it\"", true)]
    [InlineData("\"value\":\"low\",\"chosen\"", "\"value\":\"high\",\"chosen\"", false), InlineData("\"chosen\":\"low\"", "\"chosen\":\"high\"", false), InlineData("{\"value\":\"off\",\"name\":\"Off\"},", "", false)]
    [InlineData("\"value\":\"off\"", "\"value\":\"none\"", false), InlineData("{\"value\":\"off\"", "{\"value\":\"new\",\"name\":\"New\"},{\"value\":\"off\"", true), InlineData("\"part\":\"mise\"", "\"part\":\"home\"", false)]
    public void Of_a_setting_the_words_may_change_and_a_choice_or_a_value_may_not_go(string was, string now, bool same)
    {
        const string Before = """{"settings":[{"id":"mise.sound","part":"mise","title":"Sound","description":"All of it","group":"Cooking","choices":[{"value":"off","name":"Off"},{"value":"low","name":"Quiet"}],"value":"low","chosen":"low"}]}""";
        Assert.Contains(was, Before, StringComparison.Ordinal);
        var after = Before.Replace(was, now, StringComparison.Ordinal);
        foreach (var back in new[] { false, true })
        {
            var (saw, sees) = back ? (after, Before) : (Before, after);
            if (same) SeesTheSame(TheirSettings, saw, sees, back);
            else Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => SeesTheSame(TheirSettings, saw, sees, back));
        }
    }

    [Theory]
    [InlineData("\"Asks Lumen\"", "\"Asks Foyer's Lumen\"", true), InlineData("\"Lumen\"", "\"Asking Lumen\"", true)]
    [InlineData("\"allowed\":true", "\"allowed\":false", false)]
    public void Of_a_permission_the_words_may_change_and_never_whether_its_allowed(string was, string now, bool same)
    {
        const string Before = """{"parts":[{"id":"feeding","permissions":[{"id":"feeding.lumen","title":"Lumen","description":"Asks Lumen","allowed":true}]}]}""";
        Assert.Contains(was, Before, StringComparison.Ordinal);
        var after = Before.Replace(was, now, StringComparison.Ordinal);
        foreach (var back in new[] { false, true })
        {
            if (same) SeesTheSame(TheirAccess, Before, after, back);
            else Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => SeesTheSame(TheirAccess, Before, after, back));
        }
    }

    /// <summary>What these say, less what those have no word for: a version may say more of a thing. Only where lists may grow is a thing left out that those don't have; elsewhere every one stays, so one lost or added shows.</summary>
    private static string InBoth(string these, string those, bool grows)
    {
        static string? Key(JsonNode? of) => of is JsonObject o ? (string?)(o["id"] ?? o["kind"]) : null;
        JsonNode? Kept(JsonNode? mine, JsonNode? others) => (mine, others) switch
        {
            (JsonObject a, JsonObject b) => new JsonObject(a.Where(p => b.ContainsKey(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Kept(p.Value, b[p.Key])))),
            (JsonArray a, JsonArray b) when grows && a.Concat(b).All(x => Key(x) is not null) => new JsonArray([.. from x in a join y in b on Key(x) equals Key(y) orderby Key(x) select Kept(x, y)]),
            (JsonArray a, JsonArray b) when !grows && a.Count == b.Count => new JsonArray([.. a.Zip(b, Kept)]),
            _ => mine?.DeepClone(),
        };
        var kept = Kept(JsonNode.Parse(these), JsonNode.Parse(those))!.ToJsonString();
        if (grows) Assert.Matches("\"(id|kind)\"", kept);
        else Assert.NotEqual("{}", kept);
        return kept;
    }

    /// <summary>Others who sign in for the first time, one of Alex's first name and one of the baby's, are people of their own with nothing of anybody's.</summary>
    private static async Task NobodyElseAsync(Running foyer, NpgsqlDataSource data, string alex, string sam, string robin)
    {
        foreach (var stranger in new[] { AnotherAlex, NamedAsTheBaby })
        {
            var id = await foyer.SignInAsync(stranger);
            Assert.DoesNotContain(id, new[] { alex, sam, robin });
            Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.person_access WHERE person_id = '{id}'"));
            using var api = await foyer.ApiAsync(stranger);
            Assert.NotEqual(HttpStatusCode.OK, (await api.GetAsync("/prospera/v1/accounts", Ct)).StatusCode);
        }

        Assert.Equal("", await SqlAsync(data, $"SELECT subject FROM home.people WHERE id = '{robin}'"));
    }

    /// <summary>What <c>deploy/check-people.sh</c> would say: every count as it should be, but for the one only Mise knows.</summary>
    /// <param name="prospera">What it says of the sign-ins Prospera knows.</param>
    private static async Task NobodyTwiceAsync(NpgsqlDataSource data, string prospera)
    {
        await using var command = data.CreateCommand(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("FOYER_CHECK")!, Ct));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var odd = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            var (says, count, should) = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
            if (says.Contains("Prospera", StringComparison.Ordinal)) Assert.Equal(prospera, count);
            if (says == "Subjects Mise knows and Foyer doesn't") Assert.Equal("1", count);
            else if (should.Length > 0 && count != "not known yet" && should != "should be " + count) odd.Add(says);
        }

        Assert.Empty(odd);
    }

    private static async Task<Dictionary<string, string>> SeenAsync(HttpClient who)
    {
        var seen = new Dictionary<string, string>();
        foreach (var path in Seen)
        {
            using var answer = await who.GetAsync(path, Ct);
            seen[path] = await answer.Content.ReadAsStringAsync(Ct);
            Assert.True(answer.IsSuccessStatusCode, $"{path}: {(int)answer.StatusCode} {seen[path]}");
        }

        return seen;
    }

    private static async Task<JsonElement> SentAsync(HttpClient who, HttpMethod method, string path, object body)
    {
        using var answer = await who.SendAsync(new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) }, Ct);
        var said = await answer.Content.ReadAsStringAsync(Ct);
        Assert.True(answer.IsSuccessStatusCode, $"{method} {path}: {(int)answer.StatusCode} {said}");
        return JsonDocument.Parse(said).RootElement;
    }

    /// <summary>What's in use of a setting of the house: "false" is as usual, so no row says it.</summary>
    private static async Task<string?> ColesAsync(HttpClient who) =>
        (await who.GetFromJsonAsync<JsonElement>("/v1/settings", Ct)).GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "mise.coles").GetProperty("value").GetString();

    private static string Id(JsonElement made) => made.GetProperty("id").GetString()!;

    private static async Task<string> MeAsync(HttpClient who) =>
        Id((await who.GetFromJsonAsync<JsonElement>("/v1/people", Ct)).GetProperty("people").EnumerateArray().Single(p => p.TryGetProperty("isMe", out var me) && me.GetBoolean()));

    private static Task<string> PlacesAsync(NpgsqlDataSource data) =>
        SqlAsync(data, "SELECT string_agg(p.name || ':' || m.kind, ',' ORDER BY p.name COLLATE \"C\") FROM home.people p JOIN home.memberships m ON m.person_id = p.id");

    /// <summary>Every row of every table, as they are with no server running.</summary>
    private static async Task<Dictionary<string, List<string>>> RowsAsync(NpgsqlDataSource data)
    {
        var tables = await SqlAsync(data, "SELECT string_agg(quote_ident(schemaname) || '.' || quote_ident(tablename), '|' ORDER BY 1) FROM (SELECT * FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')) t");
        var rows = new Dictionary<string, List<string>>();
        foreach (var table in tables.Split('|').Except(TheServersOwn)) rows[table] = await ListAsync(data, $"SELECT to_jsonb(t)::text FROM {table} t");
        foreach (var part in new[] { "home", "mise", "prospera", "feeding", "potager", "tablinum" }) Assert.Contains(rows, r => r.Key.StartsWith(part + ".", StringComparison.Ordinal) && !r.Key.Contains("__") && r.Value.Count > 0);
        return rows;
    }

    /// <summary>Each row that was there still is, with the same in every column it had. There may be new columns, rows and tables.</summary>
    private static async Task SameRowsAsync(NpgsqlDataSource data, Dictionary<string, List<string>> before)
    {
        if (before.TryGetValue(Medicines, out var medicines) && medicines.Count > 0 && await IsActiveIsGoneAsync(data)) await GivenAsBeforeAsync(data, before);
        foreach (var (table, rows) in before)
        {
            if (rows.Count == 0) continue;
            if (table == Moves)
            {
                await OnlyForwardAsync(data, rows);
                continue;
            }

            if (table == Due)
            {
                await SameWorkAsync(data, rows);
                continue;
            }

            using var first = JsonDocument.Parse(rows[0]);
            var had = string.Join(',', first.RootElement.EnumerateObject().Where(c => (table, c.Name) != WorkedOut).Select(c => $"'{c.Name}'"));
            var now = await ListAsync(data, $"SELECT (SELECT jsonb_object_agg(c.key, c.value) FROM jsonb_each(to_jsonb(t)) c WHERE c.key IN ({had}))::text FROM {table} t");
            var still = table == WorkedOut.Table ? [.. rows.Select(r => LessColumn(r, WorkedOut.Column))] : rows;
            var others = new List<string>();
            foreach (var row in now.Select(r => table == WorkedOut.Table ? LessColumn(r, WorkedOut.Column) : r)) if (!still.Remove(row)) others.Add(row);
            if (still.Count > 0 && table.StartsWith("mise.", StringComparison.Ordinal)) await NowLinkedAsync(data, table, still, others);
            Assert.True(still.Count == 0, $"{table} lost or changed: {string.Join(" ", still.Take(3))}");
        }
    }

    /// <summary>
    /// Takes off the rows whose only change is that Mise wrote which of Foyer's people it was, where nothing was said
    /// before: a version that links them does so as it starts, for what one that doesn't had written.
    /// </summary>
    private static async Task NowLinkedAsync(NpgsqlDataSource data, string table, List<string> still, List<string> others)
    {
        var people = await ListAsync(data, "SELECT id::text FROM home.people");
        var signIns = await ListAsync(data, "SELECT person_id::text || ' ' || subject FROM home.sign_ins");
        foreach (var row in still.ToList())
        {
            var was = JsonNode.Parse(row)!.AsObject();
            var match = others.Find(o =>
            {
                var now = JsonNode.Parse(o)!.AsObject();
                var changed = was.Where(c => !JsonNode.DeepEquals(c.Value, now[c.Key])).Select(c => c.Key).ToList();
                return changed.Count > 0 && changed.All(c => c.EndsWith("person_id", StringComparison.Ordinal) && was[c] is null && now[c] is { } id && people.Contains((string)id!))
                    && (table != "mise.people" || signIns.Contains($"{(string)now["person_id"]!} {(string?)now["subject"]}"));
            });
            if (match is null) continue;
            still.Remove(row);
            others.Remove(match);
        }
    }

    /// <summary>What Mise reads out of a recipe's own steps, by itself, when it starts and nobody has yet: the version before leaves it empty.</summary>
    private static readonly (string Table, string Column) WorkedOut = ("mise.recipes", "equipment_found");

    private static string LessColumn(string row, string column)
    {
        var all = JsonNode.Parse(row)!.AsObject();
        all.Remove(column);
        return all.ToJsonString();
    }

    /// <summary>Prospera's count of its saves, which its own triggers move with every write: a migration that adds a category moves it too.</summary>
    private const string Moves = "prospera.household_version";

    /// <summary>Every slot is there still, and none went back: an answer remembered from before would then count as today's.</summary>
    private static async Task OnlyForwardAsync(NpgsqlDataSource data, IReadOnlyList<string> before)
    {
        static Dictionary<int, long> BySlot(IEnumerable<string> rows) => rows.Select(r => JsonDocument.Parse(r).RootElement).ToDictionary(r => r.GetProperty("slot").GetInt32(), r => r.GetProperty("moves").GetInt64());
        var (had, now) = (BySlot(before), BySlot(await ListAsync(data, $"SELECT to_jsonb(t)::text FROM {Moves} t")));
        Assert.All(had, slot => Assert.True(now.TryGetValue(slot.Key, out var moves) && moves >= slot.Value, $"{Moves}: slot {slot.Key} went from {slot.Value} to {(now.ContainsKey(slot.Key) ? moves.ToString(System.Globalization.CultureInfo.InvariantCulture) : "nothing")}"));
    }

    /// <summary>When Foyer's own work is next due: all of it is due as a container starts, so the times are never what they were.</summary>
    private const string Due = "home.due";

    /// <summary>The same work, each once and whose it was, and no count of changes that went back: whoever had it would take a change for seen.</summary>
    private static async Task SameWorkAsync(NpgsqlDataSource data, IReadOnlyList<string> before)
    {
        static Dictionary<(string, string, string, string), long> ByWork(IEnumerable<string> rows) => rows.Select(r => JsonDocument.Parse(r).RootElement)
            .ToDictionary(r => (r.GetProperty("id").GetString()!, r.GetProperty("household_id").ToString(), r.GetProperty("part").GetString()!, r.GetProperty("job").GetString()!), r => r.GetProperty("turn").GetInt64());
        var (had, now) = (ByWork(before), ByWork(await ListAsync(data, $"SELECT to_jsonb(t)::text FROM {Due} t")));
        Assert.All(had, work => Assert.True(now.TryGetValue(work.Key, out var turn) && turn >= work.Value, $"{Due}: {work.Key} is gone, or went back from {work.Value}"));
        Assert.Equal(now.Count, now.Keys.Select(w => (w.Item2, w.Item3, w.Item4)).Distinct().Count());
    }

    private const string Medicines = "feeding.\"Medicines\"", ForBabies = "feeding.\"MedicinesForBabies\"";

    private static async Task<bool> IsActiveIsGoneAsync(NpgsqlDataSource data) =>
        await SqlAsync(data, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'feeding' AND table_name = 'Medicines' AND column_name = 'IsActive'") == "0";

    /// <summary>
    /// The one column that may go, Medicines.IsActive (DropTheVersionBefore), and only where it said the same as every child's "Given". It's taken out of the
    /// rows of before, and every other column is still compared.
    /// </summary>
    private static async Task GivenAsBeforeAsync(NpgsqlDataSource data, Dictionary<string, List<string>> before)
    {
        var had = before[Medicines].Select(r => JsonNode.Parse(r)!.AsObject()).ToList();
        // It had gone already.
        if (!had[0].ContainsKey("IsActive")) return;
        var given = before[ForBabies].Select(r => JsonNode.Parse(r)!).ToLookup(r => (int)r["MedicineId"]!, r => (bool)r["Given"]!);
        foreach (var medicine in had)
        {
            var said = given[(int)medicine["Id"]!].DefaultIfEmpty(false).Distinct().ToList();
            Assert.True(said.Count == 1 && said[0] == (bool)medicine["IsActive"]!, "feeding: a medicine's IsActive went, and wasn't what its Given said.");
            medicine.Remove("IsActive");
        }

        // As PostgreSQL writes it, to be compared with what it writes now.
        await using var again = data.CreateCommand("SELECT v::jsonb::text FROM unnest($1) v");
        again.Parameters.AddWithValue(had.Select(m => m.ToJsonString()).ToArray());
        await using var reader = await again.ExecuteReaderAsync(Ct);
        before[Medicines].Clear();
        while (await reader.ReadAsync(Ct)) before[Medicines].Add(reader.GetString(0));
    }

    /// <summary>What the rehearsal lets by, and that it's nothing else. Run with the rest: it needs no published version.</summary>
    [Theory]
    [InlineData("", null), InlineData("DROP COLUMN \"IsActive\"", null), InlineData("DROP COLUMN \"IsActive\", DROP COLUMN \"Notes\"", "Medicines\" lost or changed"), InlineData("DROP COLUMN \"Notes\"", "Medicines\" lost or changed")]
    [InlineData("DROP COLUMN \"IsActive\"; UPDATE feeding.\"Medicines\" SET \"Notes\" = 'Other' WHERE \"Id\" = 2", "Medicines\" lost or changed"), InlineData("DROP COLUMN \"IsActive\"; DELETE FROM feeding.\"Medicines\" WHERE \"Id\" = 2", "Medicines\" lost or changed")]
    [InlineData("DROP COLUMN \"IsActive\"; UPDATE feeding.\"AppSettings\" SET \"Key\" = 'BabyProfile.before'", "AppSettings\" lost or changed")]
    [InlineData("differs; DROP COLUMN \"IsActive\"", "wasn't what its Given said"), InlineData("unsaid; DROP COLUMN \"IsActive\"", "wasn't what its Given said")]
    public async Task Of_a_medicine_only_the_old_column_may_go_and_only_if_given_says_the_same(string change, string? wrong)
    {
        await using var data = NpgsqlDataSource.Create(await services.NewDatabaseAsync());
        await SqlAsync(data, """
            CREATE SCHEMA feeding;
            CREATE TABLE feeding."Medicines" ("Id" int, "Name" text, "Notes" text, "At" timestamptz, "Most" numeric, "IsActive" boolean);
            CREATE TABLE feeding."MedicinesForBabies" ("BabyId" int, "MedicineId" int, "Given" boolean);
            CREATE TABLE feeding."AppSettings" ("Key" text, "Value" text);
            INSERT INTO feeding."Medicines" VALUES (1, 'It’s "given" <&>', 'Caf\u00e9', '2026-06-01T01:02:03.123456Z', 4.50, true), (2, 'Stopped', NULL, now(), NULL, false), (3, 'Unsaid', '', now(), 1, false);
            INSERT INTO feeding."MedicinesForBabies" VALUES (1, 1, true), (1, 2, false);
            INSERT INTO feeding."AppSettings" VALUES ('BabyProfile', '{}');
            """);
        if (change.StartsWith("differs; ", StringComparison.Ordinal)) await SqlAsync(data, """UPDATE feeding."MedicinesForBabies" SET "Given" = true WHERE "MedicineId" = 2""");
        if (change.StartsWith("unsaid; ", StringComparison.Ordinal)) await SqlAsync(data, """UPDATE feeding."Medicines" SET "IsActive" = true WHERE "Id" = 3""");
        var before = new Dictionary<string, List<string>>();
        foreach (var table in new[] { Medicines, ForBabies, "feeding.\"AppSettings\"" }) before[table] = await ListAsync(data, $"SELECT to_jsonb(t)::text FROM {table} t");
        var drop = change.IndexOf("DROP", StringComparison.Ordinal);
        if (drop >= 0) await SqlAsync(data, $"ALTER TABLE {Medicines} {change[drop..]}");
        if (wrong is null) await SameRowsAsync(data, before);
        else Assert.Contains(wrong, (await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => SameRowsAsync(data, before))).Message, StringComparison.Ordinal);
    }

    private static async Task<string> SqlAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task<List<string>> ListAsync(NpgsqlDataSource data, string sql)
    {
        var all = new List<string>();
        await using var command = data.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) all.Add(reader.GetString(0));
        return all;
    }

    /// <summary>A database whose owner can do nothing else on the server, as Foyer's can't where it runs.</summary>
    private async Task<string> ItsOwnAsync()
    {
        var made = new NpgsqlConnectionStringBuilder(await services.NewDatabaseAsync());
        var role = made.Database + "_owner";
        await using (var c = new NpgsqlConnection(made.ConnectionString))
        {
            await c.OpenAsync(Ct);
            await using var give = new NpgsqlCommand($"CREATE ROLE {role} LOGIN PASSWORD 'rehearsal'; ALTER DATABASE {made.Database} OWNER TO {role}; ALTER SCHEMA public OWNER TO {role}", c);
            await give.ExecuteNonQueryAsync(Ct);
        }

        (made.Username, made.Password, made.MaxPoolSize) = (role, "rehearsal", 40);
        return made.ConnectionString;
    }

    /// <summary>Whether this version's files may name somebody by their id in the directory: asked of the program itself, as either may or may not.</summary>
    private static bool ReadsIds(string program)
    {
        var its = new System.Runtime.Loader.AssemblyLoadContext(null, isCollectible: true);
        its.Resolving += (all, name) => Path.Combine(Path.GetDirectoryName(program)!, name.Name + ".dll") is var file && File.Exists(file) ? all.LoadFromAssemblyPath(file) : null;
        try
        {
            var names = its.LoadFromAssemblyPath(program).GetType("Foyer.Host.Parts.ServersOwn", true)!.GetMethod("Names", [typeof(IConfiguration), typeof(string), typeof(ClaimsPrincipal)])!;
            return (bool)names.Invoke(null, [new ConfigurationManager { ["Home:FirstIn"] = Alex.ObjectId }, "Home:FirstIn", new ClaimsPrincipal(new ClaimsIdentity([new("oid", Alex.ObjectId), new(Roles.ClaimType, Roles.Adult)], "test"))])!;
        }
        finally
        {
            its.Unload();
        }
    }

    private static string Published(string name)
    {
        var program = Path.Combine(Environment.GetEnvironmentVariable(name) ?? "", "Foyer.Host.dll");
        Assert.True(File.Exists(program), $"{name} isn't a published Foyer: use scripts/rehearse-deploy.sh.");
        return program;
    }

    private async Task<Running> RunningAsync(string program, string database, string keys, string named)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(program), RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])
        [
            program, $"--urls=http://localhost:{port}", $"--Self:BaseUrl=http://localhost:{port}/", $"--Self:FrontUrl=http://localhost:{port}/", "--Modules=foyer,mise,prospera,potager,tablinum,feeding",
            $"--ConnectionStrings:foyer={database}", $"--DataProtection:KeysPath={keys}", $"--Auth:Authority={services.LikeEntra}", "--Auth:RequireHttpsMetadata=false", $"--Home:FirstIn={named}", $"--Foyer:RunBy={named}",
        ]) start.ArgumentList.Add(argument);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        // Nothing outside this machine is asked for anything.
        foreach (var name in new[] { "http_proxy", "https_proxy", "all_proxy" }) start.Environment[name] = "http://127.0.0.1:9";
        start.Environment["no_proxy"] = "localhost,127.0.0.1";
        var foyer = new Running(Process.Start(start)!, new Uri($"http://localhost:{port}/"), services.LikeEntra) { KnowsBy = named, ReadsIds = ReadsIds(program) };
        try
        {
            await foyer.ReadyAsync();
            return foyer;
        }
        catch
        {
            await foyer.DisposeAsync();
            throw;
        }
    }

    private sealed class Running : IAsyncDisposable
    {
        private readonly Process process;
        private readonly Uri address;
        private readonly string issuer;
        private readonly Queue<string> said = new();

        public Running(Process process, Uri address, string issuer)
        {
            (this.process, this.address, this.issuer) = (process, address, issuer);
            void Keep(object _, DataReceivedEventArgs line)
            {
                if (line.Data is null) return;
                lock (said)
                {
                    said.Enqueue(line.Data);
                    if (said.Count > 60) said.Dequeue();
                }
            }

            process.OutputDataReceived += Keep;
            process.ErrorDataReceived += Keep;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        public async Task ReadyAsync()
        {
            using var http = new HttpClient { BaseAddress = address };
            for (var i = 0; i < 240 && !process.HasExited; i++)
            {
                try
                {
                    if ((await http.GetAsync("/health/ready", Ct)).IsSuccessStatusCode)
                    {
                        await Arrangement.SettleAsync();
                        return;
                    }
                }
                catch (HttpRequestException)
                {
                    // Not listening yet.
                }

                await Task.Delay(500, Ct);
            }

            lock (said) Assert.Fail("It didn't start:\n" + string.Join('\n', said));
        }

        /// <summary>Through the provider and the pages, as a browser does. The person's id.</summary>
        public async Task<string> SignInAsync((string Subject, string Name, string Username, string ObjectId) who)
        {
            using var browser = await BrowserAsync(who);
            using var api = await ApiAsync(who);
            return await MeAsync(api);
        }

        /// <summary>What the server's files say of who's named.</summary>
        public string KnowsBy { get; init; } = "";

        /// <summary>Whether this version can: from ADR-0014's step 3.</summary>
        public bool ReadsIds { get; init; }

        /// <summary>As someone the server's files name: whoever isn't in Prospera yet may let themselves in.</summary>
        public async Task LetInAsync((string Subject, string Name, string Username, string ObjectId) who, string id)
        {
            using var browser = await BrowserAsync(who);
            var token = System.Text.RegularExpressions.Regex.Match(await browser.GetStringAsync("/people/" + id, Ct), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            using var answer = await browser.PostAsync("/people/access", new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("id", id), new("shown", "prospera"), new("on", "prospera")]), Ct);
            Assert.True(answer.Headers.Location?.OriginalString.Contains("saved=1", StringComparison.Ordinal), Uri.UnescapeDataString(answer.Headers.Location?.OriginalString ?? ""));
        }

        public async Task<HttpClient> BrowserAsync((string Subject, string Name, string Username, string ObjectId) who)
        {
            var browser = new HttpClient(new Arrangement.Cookies()) { BaseAddress = address };
            await SignInOnAsync(browser, who);
            return browser;
        }

        /// <summary>The name of the cookie that has the session.</summary>
        public async Task<string> SignInOnAsync(HttpClient browser, (string Subject, string Name, string Username, string ObjectId) who)
        {
            var challenge = await browser.GetAsync("/", Ct);
            using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var login = await provider.PostAsync(challenge.Headers.Location, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = who.Subject }), Ct);
            using var back = await browser.GetAsync(login.Headers.Location, Ct);
            Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
            return back.Headers.GetValues("Set-Cookie").Select(c => c.Split('=')[0]).Single(n => n is "foyer.auth" or "foyer.session");
        }

        public async Task<HttpClient> ApiAsync((string Subject, string Name, string Username, string ObjectId) who)
        {
            using var http = new HttpClient();
            using var answer = await http.PostAsync(issuer + "/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = who.Subject, ["client_secret"] = "unused", ["scope"] = "openid",
            }), Ct);
            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Ct));
            return new HttpClient { BaseAddress = address, DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("access_token").GetString()) } };
        }

        /// <summary>Asked to stop, as a deploy does, and only then made to.</summary>
        public async ValueTask DisposeAsync()
        {
            if (!process.HasExited)
            {
                using (var asked = Process.Start("kill", ["-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)])) await asked.WaitForExitAsync(CancellationToken.None);
                using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await process.WaitForExitAsync(patience.Token);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                }
            }

            process.Dispose();
        }
    }
}
