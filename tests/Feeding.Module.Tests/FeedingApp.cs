using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Foyer;
using Foyer.Host;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests;

/// <summary>Foyer with Feeding in it, listening on a real port, on a database of its own.</summary>
public sealed class FeedingApp : IAsyncDisposable
{
    private readonly Containers containers;
    private readonly string keys;
    private readonly bool beside;
    private readonly int port = Ports.Free();
    private WebApplication app = null!;
    private WebApplication? own; // Feeding's own server, when split

    public Uri Address => new($"http://localhost:{port}/");
    public string Database { get; }

    /// <summary>The same, for a test's own SQL: Feeding's tables by their plain names.</summary>
    public string Tables => Containers.Plainly(Database);

    /// <summary>For a test that reaches behind the API, which is then about the first child until it says otherwise. The server's own work never takes that from it.</summary>
    public IServiceProvider Services
    {
        get
        {
            if (Feeding.Data.WhoseRecords.BabyOrNull is null) Feeding.Data.WhoseRecords.Of(1);
            return app.Services.InTheirHome();
        }
    }

    /// <summary>Of the server Feeding itself runs in.</summary>
    public IServiceProvider Own => (own ?? app)!.Services.InTheirHome();

    private FeedingApp(Containers containers, string database, string? keys = null) =>
        (this.containers, Database, this.keys, beside) = (containers, database, keys ?? Directory.CreateTempSubdirectory("feeding-keys-").FullName, keys is not null);

    /// <summary>A second container with the same parts on the same database and with the same keys, at an address of its own. Dispose of it first.</summary>
    public async Task<FeedingApp> BesideAsync(params string[] extra)
    {
        var f = new FeedingApp(containers, Database, keys);
        f.app = await f.ServeAsync(f.port, extra);
        return f;
    }

    /// <summary>Two containers started at once on one database, as a deploy of several does.</summary>
    public static async Task<(FeedingApp One, FeedingApp Other)> TwoAtOnceAsync(Containers containers, string database)
    {
        var one = new FeedingApp(containers, database);
        var other = new FeedingApp(containers, database, one.keys);
        var (first, second) = (one.ServeAsync(one.port, []), other.ServeAsync(other.port, []));
        (one.app, other.app) = (await first, await second);
        return (one, other);
    }

    public static Task<FeedingApp> StartAsync(Containers containers, string? database = null, params string[] extra) => StartAsync(containers, database, false, extra);

    /// <summary>Whole, or <paramref name="split"/>: Feeding in a server of its own behind Foyer's, whose address is still the only one used.</summary>
    public static async Task<FeedingApp> StartAsync(Containers containers, string? database, bool split, params string[] extra)
    {
        var f = new FeedingApp(containers, database ?? await containers.NewDatabaseAsync());
        if (!split)
        {
            f.app = await f.ServeAsync(f.port, extra);
            return f;
        }

        // Together, as containers start.
        var port = Ports.Free();
        var (front, own) = (f.ServeAsync(f.port, ["--Modules=foyer", $"--Remote:feeding=http://127.0.0.1:{port}", .. extra]), f.ServeAsync(port, ["--Modules=feeding", $"--Self:FrontUrl=http://127.0.0.1:{f.port}/", .. extra]));
        (f.app, f.own) = (await front, await own);
        // As long as each keeps what it knows of the parts, and a little, as a timer may be early.
        await Task.Delay(Foyer.Host.Parts.PartsStore.LagOf(f.app.Services.GetRequiredService<ISettings>()) + TimeSpan.FromMilliseconds(50));
        return f;
    }

    private async Task<WebApplication> ServeAsync(int at, string[] extra)
    {
        var server = FoyerApp.Create(
        [
            "--environment=Testing", $"--urls=http://127.0.0.1:{at};http://[::1]:{at}", $"--Self:BaseUrl=http://127.0.0.1:{at}/",
            $"--ConnectionStrings:foyer={Database}", $"--DataProtection:KeysPath={keys}", $"--Auth:Authority={containers.Issuer}", "--Auth:RequireHttpsMetadata=false", "--Auth:AssistantScope=assistant", "--Auth:Assistants:helper=Helper",
            // A page leaves a part out that takes a second, and on a busy machine the first answer can.
            "--Home:PartAnswer=5000",
            $"--Logging:LogLevel:Default={Environment.GetEnvironmentVariable("FOYER_TEST_LOG") ?? "None"}", .. extra,
        ], [new FeedingModule { LumenStarts = true }]);
        // What it starts goes on for as long as it runs, and must say itself which child it's about.
        using (Feeding.Data.WhoseRecords.Nobody()) await server.StartFoyerAsync();
        return server;
    }

    /// <summary>A browser as far as cookies go, signed in through the provider. "child-robin" is a child; anyone else is an adult.</summary>
    public async Task<HttpClient> SignInAsync(string username)
    {
        var browser = NewBrowser();
        var challenge = await browser.GetAsync("/");
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var login = await provider.PostAsync(challenge.Headers.Location, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = username }));
        var signedIn = await browser.GetAsync(login.Headers.Location);
        return signedIn.StatusCode == HttpStatusCode.Redirect ? browser : throw new InvalidOperationException($"The callback didn't sign in: {(int)signedIn.StatusCode}");
    }

    /// <summary>What nobody has until an adult gives it to them (<see cref="Permission.StartsOff"/>): to whoever this browser is signed in as, or to the API's own person.</summary>
    public async Task GiveAsync(string permission, string to = "test-parent")
    {
        // They're somebody here once they've asked for something.
        using (var person = await ApiAsync()) (await person.GetAsync("/v1/assistants")).EnsureSuccessStatusCode();
        await using var data = Npgsql.NpgsqlDataSource.Create(Database);
        await using var give = data.CreateCommand("INSERT INTO home.person_access (person_id, what, allowed, updated_at) SELECT id, $1, true, now() FROM home.people WHERE subject = $2");
        give.Parameters.Add(new Npgsql.NpgsqlParameter { Value = permission });
        give.Parameters.Add(new Npgsql.NpgsqlParameter { Value = to });
        if (await give.ExecuteNonQueryAsync() != 1) throw new InvalidOperationException($"There's no {to} here.");
        await Task.Delay(1500); // What someone may do is a second old at most.
    }

    /// <summary>Turns one of Feeding's features off or on, for the household or one child, as an adult does in Foyer's settings, and waits until every server here goes by it.</summary>
    public async Task TurnAsync(string feature, bool on, int? child = null)
    {
        using var adult = await ApiAsync();
        using var answer = await adult.PutAsync("/v1/settings/" + feature, new StringContent(JsonSerializer.Serialize(child is null ? new { value = on ? "true" : "false" } : (object)new { value = on ? "true" : "false", subject = $"{child}" }), System.Text.Encoding.UTF8, "application/json"));
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"{feature}: {(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
        foreach (var server in new[] { app, own }.OfType<WebApplication>())
        {
            var features = server.Services.InTheirHome().GetRequiredService<IFeatures>();
            for (var tries = 0; (child is null ? features.On(feature) : features.On(feature, $"{child}")) != on; tries++)
            {
                if (tries > 200) throw new TimeoutException($"{feature} isn't {(on ? "on" : "off")} yet.");
                await Task.Delay(50);
            }
        }
    }

    /// <summary>Sets one of Feeding's settings to be the home's, one child's, or <paramref name="own"/>: "test-parent"'s, who the API's adult is. As they do in Foyer's settings, and waits until every server here has heard.</summary>
    public async Task SetAsync(string setting, string value, int? child = null, bool own = false)
    {
        using var adult = await ApiAsync();
        object said = child is null ? new { value } : new { value, subject = $"{child}" };
        using var answer = await adult.PutAsync((own ? "/v1/people/me/settings/" : "/v1/settings/") + setting, new StringContent(JsonSerializer.Serialize(said), System.Text.Encoding.UTF8, "application/json"));
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"{setting}: {(int)answer.StatusCode} {await answer.Content.ReadAsStringAsync()}");
        // Each server looks for changes about once a second.
        if (this.own is not null) await Task.Delay(3000);
    }

    public HttpClient NewBrowser() => new(new Cookies()) { BaseAddress = Address };

    /// <summary>An API client whose role comes from the scope asked for: "parent" or "child".</summary>
    public Task<HttpClient> ApiAsync(string scope = "parent") => TokenAsync(scope, "tests");

    /// <summary>An assistant, and the person it's for has let it use Feeding: to look, or to make changes too.</summary>
    public async Task<HttpClient> AssistantAsync(bool changes = true)
    {
        using (var person = await ApiAsync()) (await person.GetAsync("/v1/assistants")).EnsureSuccessStatusCode();
        await using var data = Npgsql.NpgsqlDataSource.Create(Database);
        await using var grant = data.CreateCommand("INSERT INTO home.assistant_grants SELECT id, 'helper', p, $1, NULL, now() FROM home.people, unnest(ARRAY['feeding','home']) p WHERE subject = 'test-parent' ON CONFLICT DO NOTHING");
        grant.Parameters.Add(new Npgsql.NpgsqlParameter { Value = changes });
        await grant.ExecuteNonQueryAsync();
        return await TokenAsync("assistant parent", "helper");
    }

    private async Task<HttpClient> TokenAsync(string scope, string client)
    {
        using var http = new HttpClient();
        var answer = await http.PostAsync(containers.Issuer + "/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = client, ["client_secret"] = "unused", ["scope"] = "openid " + scope,
        }));
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        return new HttpClient { BaseAddress = Address, DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("access_token").GetString()) } };
    }

    /// <summary>Stops answering, as when a phone has no signal, until <see cref="ReturnAsync"/>. Its database and sessions are kept.</summary>
    public async Task GoAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public async Task ReturnAsync() => app = await ServeAsync(port, []);

    public async ValueTask DisposeAsync()
    {
        foreach (var server in (WebApplication?[])[app, own])
        {
            if (server is null) continue;
            await server.StopAsync();
            await server.DisposeAsync();
        }

        if (!beside) Directory.Delete(keys, true);
    }

    /// <summary>Keeps every cookie and sends them all. .NET's own jar won't send a Secure one over http, as a browser does to localhost.</summary>
    private sealed class Cookies() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> jar = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!jar.IsEmpty) request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", jar.Select(c => $"{c.Key}={c.Value}")));
            var response = await base.SendAsync(request, ct);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var all) ? all : [])
            {
                var pair = set.Split(';')[0].Split('=', 2);
                if (pair[1].Length == 0) jar.TryRemove(pair[0], out _); else jar[pair[0]] = pair[1];
            }

            return response;
        }
    }
}
