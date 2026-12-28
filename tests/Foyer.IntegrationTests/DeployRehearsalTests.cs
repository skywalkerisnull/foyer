using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Foyer.Tests;

/// <summary>
/// A deploy as the household would have it: the version before and this one, each as it's published and with the real parts, one after the other on
/// one database. Forward, back a version, and forward again. Everyone in it is made up. Run by <c>scripts/rehearse-deploy.sh</c>, which builds both; no tier runs it.
/// </summary>
public sealed class DeployRehearsalTests(Services services)
{
    // As Entra gives them: a subject that says nothing of whose it is, and the id everyone has in the directory.
    private static readonly Someone Alex = new("Zq3x-Alx_7fKd20aVnT", "Alex Example", "6f0c1a52-0000-4000-8000-0000000000a1");
    private static readonly Someone Sam = new("Hw81-Smm_e5Rb93cYpL", "Sam Example", "6f0c1a52-0000-4000-8000-0000000000a2");
    private static readonly Someone Jo = new("Nt46-Joo_u2Mg58dXsQ", "Jo Example", "6f0c1a52-0000-4000-8000-0000000000a3");
    private static readonly Someone AnotherAlex = new("Kc29-Oth_r8Wj17eBzU", "Alex Other", "6f0c1a52-0000-4000-8000-0000000000b1");
    private static readonly Someone NamedAsTheBaby = new("Pv57-Wil_y4Lh36fCxE", "Wilhelmina Other", "6f0c1a52-0000-4000-8000-0000000000b2");

    /// <summary>What servers write by themselves as they start: which parts are up, and that settings are to be read again.</summary>
    private static readonly string[] TheServersOwn = ["home.parts", "home.settings_version"];

    /// <summary>What someone sees of everything they have, in every part.</summary>
    private static readonly string[] Seen =
    [
        "/v1/people/me/access", "/v1/people/me/settings", "/v1/time-zone", "/v1/notification-preferences", "/mise/v1/recipes", "/mise/v1/pantry-items", "/prospera/v1/me", "/prospera/v1/people",
        "/prospera/v1/accounts", "/feeding/v1/baby", "/feeding/v1/nappies", "/potager/v1/beds", "/tablinum/v1/things", "/tablinum/v1/work",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Explicit = true)]
    public async Task Forward_back_a_version_and_forward_again()
    {
        var (before, after) = (Published("FOYER_BEFORE"), Published("FOYER_AFTER"));
        var database = await ItsOwnAsync();
        await using var data = NpgsqlDataSource.Create(database);
        var keys = Directory.CreateTempSubdirectory("foyer-rehearsal-");
        try
        {
            string alex, sam, robin;
            Dictionary<string, string> alexs, sams;
            Dictionary<string, List<string>> rows;

            // The version before, with a household that has been using it.
            await using (var old = await RunningAsync(before, database, keys.FullName))
            {
                (alex, sam) = (await old.SignInAsync(Alex), await old.SignInAsync(Sam));
                using var a = await old.ApiAsync(Alex);
                using var s = await old.ApiAsync(Sam);
                robin = Id(await SentAsync(a, HttpMethod.Post, "/v1/people", new { name = "Robin", role = "HOUSEHOLD_ROLE_CHILD" }));
                await UseEveryPartAsync(a, s, alex, sam);
                await SentAsync(a, HttpMethod.Put, "/v1/settings/mise.coles", new { value = "true" });
                await SentAsync(a, HttpMethod.Patch, "/v1/time-zone", new { chosen = "Australia/Perth" });
                await SentAsync(s, HttpMethod.Put, "/v1/people/me/settings/home.week_starts", new { value = "Sunday" });
                await TurnOverFirstNotificationAsync(s);
                await Arrangement.SettleAsync();
                (alexs, sams) = (await SeenAsync(a), await SeenAsync(s));
                // Not two empty households compared.
                foreach (var (path, has) in new[] { ("/mise/v1/recipes", "Laksa"), ("/mise/v1/pantry-items", "Rice"), ("/prospera/v1/accounts", "Everyday"), ("/feeding/v1/baby", "Wilhelmina"), ("/feeding/v1/nappies", "NAPPY_SIZE_SMALL"), ("/potager/v1/beds", "Back fence"), ("/tablinum/v1/things", "Dishwasher"), ("/tablinum/v1/work", "New filter"), ("/v1/time-zone", "Australia/Perth") })
                    Assert.Contains(has, alexs[path]);
                Assert.Contains("Sunday", sams["/v1/people/me/settings"]);
                Assert.NotEqual(alexs["/v1/notification-preferences"], sams["/v1/notification-preferences"]);
            }

            rows = await RowsAsync(data);
            await NobodyTwiceAsync(data, []);

            // Forward.
            await using (var now = await RunningAsync(after, database, keys.FullName))
            {
                await SameRowsAsync(data, rows);
                Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.households"));
                Assert.Equal("Alex:1,Robin:2,Sam:1", await PlacesAsync(data));
                Assert.Equal("Alex,Sam", await SqlAsync(data, "SELECT string_agg(p.name, ',' ORDER BY p.name) FROM home.sign_ins s JOIN home.people p ON p.id = s.person_id AND p.subject = s.subject WHERE s.object_id IS NULL AND NOT s.unconfirmed"));
                await StillThemselvesAsync(now, data, alex, sam, alexs, sams);
                Assert.Equal("2", await SqlAsync(data, $"SELECT count(*) FROM home.sign_ins WHERE issuer = '{services.Issuer}' AND (person_id, object_id) IN (('{alex}', '{Alex.ObjectId}'), ('{sam}', '{Sam.ObjectId}'))"));
                await NobodyElseAsync(now, data, alex, sam, robin);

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
            // The other Alex is somebody else, and that's for someone who knows them to say.
            await NobodyTwiceAsync(data, ["First names more than one person has"]);

            // Back a version, on the database as this one left it. They add a child, and Jo signs in for the first time.
            string jo;
            await using (var old = await RunningAsync(before, database, keys.FullName))
            {
                await SameRowsAsync(data, rows);
                await StillThemselvesAsync(old, data, alex, sam, alexs, sams);
                jo = await old.SignInAsync(Jo);
                using var a = await old.ApiAsync(Alex);
                using var s = await old.ApiAsync(Sam);
                await SentAsync(a, HttpMethod.Post, "/v1/people", new { name = "Kim", role = "HOUSEHOLD_ROLE_CHILD" });
                await SentAsync(a, HttpMethod.Patch, $"/v1/people/{jo}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true } });
                await SentAsync(a, HttpMethod.Put, "/v1/settings/mise.coles", new { value = "false" });
                await SentAsync(s, HttpMethod.Patch, "/v1/time-zone", new { chosen = "Asia/Tokyo" });
                await SentAsync(a, HttpMethod.Post, "/mise/v1/recipes", new { title = "Pho", servings = 4 });
                await Arrangement.SettleAsync();
                (alexs, sams) = (await SeenAsync(a), await SeenAsync(s));
                Assert.Contains("Asia/Tokyo", sams["/v1/time-zone"]);
                Assert.Equal("0", await SqlAsync(data, $"SELECT count(*) FROM home.sign_ins WHERE person_id = '{jo}'"));
            }

            rows = await RowsAsync(data);

            // Forward again: whoever came meanwhile is filled in, once, and what was said there is in use.
            await using (var now = await RunningAsync(after, database, keys.FullName))
            {
                await SameRowsAsync(data, rows);
                Assert.Equal("1", await SqlAsync(data, "SELECT count(*) FROM home.households"));
                Assert.Equal("0", await SqlAsync(data, "SELECT count(*) FROM home.people p WHERE (SELECT count(*) FROM home.memberships m WHERE m.person_id = p.id) <> 1 OR (SELECT count(*) FROM home.sign_ins s WHERE s.person_id = p.id AND s.subject = p.subject) <> (p.subject IS NOT NULL)::int"));
                Assert.Equal("Alex:1,Alex 2:1,Jo:1,Kim:2,Pat:2,Robin:2,Sam:1,Wilhelmina:1", await PlacesAsync(data));
                await StillThemselvesAsync(now, data, alex, sam, alexs, sams);
                Assert.Equal(jo, await now.SignInAsync(Jo));
                Assert.Equal($"{services.Issuer} {Jo.ObjectId}", await SqlAsync(data, $"SELECT issuer || ' ' || object_id FROM home.sign_ins WHERE person_id = '{jo}'"));
                Assert.Equal("true", await SqlAsync(data, $"SELECT allowed::text FROM home.person_access WHERE person_id = '{jo}' AND what = 'prospera'"));
                Assert.Equal("false", await SqlAsync(data, "SELECT value FROM home.setting_values WHERE setting = 'mise.coles'"));
                Assert.Equal("8", await SqlAsync(data, "SELECT count(*) FROM home.people"));
            }
        }
        finally
        {
            keys.Delete(true);
        }
    }

    /// <summary>Alex, named in the server's settings, lets themselves into Prospera and Sam too, and something is written in each part.</summary>
    private static async Task UseEveryPartAsync(HttpClient a, HttpClient s, string alex, string sam)
    {
        await SentAsync(a, HttpMethod.Patch, $"/v1/people/{alex}/access", new { changes = new Dictionary<string, bool> { ["prospera"] = true } });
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
    private static async Task StillThemselvesAsync(Running foyer, NpgsqlDataSource data, string alex, string sam, Dictionary<string, string> alexs, Dictionary<string, string> sams)
    {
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
                foreach (var path in Seen) Assert.Equal(path + " " + saw[path], path + " " + sees[path]);
                if (i == 0) Assert.Equal(id, await foyer.SignInAsync(who));
            }
        }

        Assert.Equal(people, await SqlAsync(data, "SELECT count(*) FROM home.people"));
        Assert.Equal(given, await SqlAsync(data, Given));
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

    /// <summary>What <c>deploy/check-people.sh</c> would say: every count as it should be, but those named.</summary>
    private static async Task NobodyTwiceAsync(NpgsqlDataSource data, string[] but)
    {
        await using var command = data.CreateCommand(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("FOYER_CHECK")!, Ct));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var odd = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            var (says, count, should) = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
            if (should.Length > 0 && count != "not here yet" && should != "should be " + count) odd.Add(says);
        }

        Assert.Equal(but.Length, odd.Count);
        foreach (var expected in but) Assert.Contains(odd, o => o.StartsWith(expected, StringComparison.Ordinal));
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
        foreach (var (table, rows) in before)
        {
            if (rows.Count == 0) continue;
            using var first = JsonDocument.Parse(rows[0]);
            var had = string.Join(',', first.RootElement.EnumerateObject().Select(c => $"'{c.Name}'"));
            var now = await ListAsync(data, $"SELECT (SELECT jsonb_object_agg(c.key, c.value) FROM jsonb_each(to_jsonb(t)) c WHERE c.key IN ({had}))::text FROM {table} t");
            foreach (var row in now) rows.Remove(row);
            Assert.True(rows.Count == 0, $"{table} lost or changed: {string.Join(" ", rows.Take(3))}");
        }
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
        await using (var c = new NpgsqlConnection(made.ConnectionString))
        {
            await c.OpenAsync(Ct);
            await using var give = new NpgsqlCommand($"CREATE ROLE rehearsal LOGIN PASSWORD 'rehearsal'; ALTER DATABASE {made.Database} OWNER TO rehearsal; ALTER SCHEMA public OWNER TO rehearsal", c);
            await give.ExecuteNonQueryAsync(Ct);
        }

        (made.Username, made.Password, made.MaxPoolSize) = ("rehearsal", "rehearsal", 40);
        return made.ConnectionString;
    }

    private static string Published(string name)
    {
        var program = Path.Combine(Environment.GetEnvironmentVariable(name) ?? "", "Foyer.Host.dll");
        Assert.True(File.Exists(program), $"{name} isn't a published Foyer: use scripts/rehearse-deploy.sh.");
        return program;
    }

    private async Task<Running> RunningAsync(string program, string database, string keys)
    {
        var port = Ports.Free();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(program), RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])
        [
            program, $"--urls=http://localhost:{port}", $"--Self:BaseUrl=http://localhost:{port}/", $"--Self:FrontUrl=http://localhost:{port}/", "--Modules=foyer,mise,prospera,potager,tablinum,feeding",
            $"--ConnectionStrings:foyer={database}", $"--DataProtection:KeysPath={keys}", $"--Auth:Authority={services.Issuer}", "--Auth:RequireHttpsMetadata=false", $"--Home:FirstIn={Alex.Subject}",
        ]) start.ArgumentList.Add(argument);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        // Nothing outside this machine is asked for anything.
        foreach (var name in new[] { "http_proxy", "https_proxy", "all_proxy" }) start.Environment[name] = "http://127.0.0.1:9";
        start.Environment["no_proxy"] = "localhost,127.0.0.1";
        var foyer = new Running(Process.Start(start)!, new Uri($"http://localhost:{port}/"), services.Issuer);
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

    private sealed record Someone(string Subject, string Name, string ObjectId);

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
        public async Task<string> SignInAsync(Someone who)
        {
            using var browser = new HttpClient(new Arrangement.Cookies()) { BaseAddress = address };
            var challenge = await browser.GetAsync("/", Ct);
            using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            var claims = JsonSerializer.Serialize(new { name = who.Name, preferred_username = who.Name.Replace(' ', '.').ToLowerInvariant() + "@example.com", oid = who.ObjectId, roles = new[] { "parent" } });
            using var login = await provider.PostAsync(challenge.Headers.Location, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = who.Subject, ["claims"] = claims }), Ct);
            using var back = await browser.GetAsync(login.Headers.Location, Ct);
            Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
            using var api = await ApiAsync(who);
            return await MeAsync(api);
        }

        public async Task<HttpClient> ApiAsync(Someone who)
        {
            using var http = new HttpClient();
            using var answer = await http.PostAsync(issuer + "/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = who.Subject, ["client_secret"] = "unused", ["scope"] = "openid person",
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
