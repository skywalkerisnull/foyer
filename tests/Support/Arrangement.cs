using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Foyer.Host;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.StandIns;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.Tests;

/// <summary>
/// Foyer with the two stand-in parts, whole or split: the same program either way, listening on real ports. Split, each part is a
/// server of its own behind the front, as in deploy/split.yml, and only the front's address is used.
/// </summary>
public sealed class Arrangement : IAsyncDisposable
{
    private readonly Services services;
    private readonly bool split;
    private readonly string database;
    private readonly string keys;
    private readonly bool beside;
    private readonly string[] extra;
    private readonly Dictionary<string, int> ports = [];
    private readonly Dictionary<string, WebApplication> running = [];
    private readonly string[] parts;
    private Func<IModule[]>? catalogue;
    private Action<IServiceCollection>? also;

    /// <summary>What Beta publishes: empty for what it does today.</summary>
    public string[] BetaFeatures { get; set; } = [];
    public Uri Address => new($"http://localhost:{ports["foyer"]}/");
    public string Database => database;
    public string Keys => keys;

    public WebApplication Front => InIts(running["foyer"]);

    /// <summary>The server a part runs in: the front when whole.</summary>
    public WebApplication Of(string part) => InIts(running[split ? part : "foyer"]);

    /// <summary>Every server there is, the front first. What's asked of them is in no home until a test says one.</summary>
    internal IReadOnlyList<WebApplication> Servers => [running["foyer"], .. running.Where(r => r.Key != "foyer").OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Value)];

    private static WebApplication InIts(WebApplication server)
    {
        server.Services.InTheirHome();
        return server;
    }

    /// <summary>Home Assistant and Microsoft Graph, as far as Foyer can tell.</summary>
    public Outside Outside { get; private init; } = new();

    /// <summary>The weather service, as far as Foyer can tell.</summary>
    public WeatherSource Weather { get; private init; } = new();

    /// <summary>The LiteLLM gateway, as far as Lumen can tell. It's asked only with <see cref="WithLumen"/>.</summary>
    public MockGateway Gateway { get; private init; } = new();

    /// <summary>The settings that say there's a gateway.</summary>
    public static readonly string[] WithLumen = ["--Lumen:LiteLlm:BaseUrl=http://gateway.example:4000", "--Lumen:LiteLlm:ApiKey=" + MockGateway.Key, "--Lumen:LiteLlm:DefaultModel=mock", "--Lumen:SentTo=Nobody Pty Ltd"];

    /// <summary>The settings that give Foyer a client at Google, which is <see cref="Outside"/>.</summary>
    public static readonly string[] WithGoogle = ["--Google:ClientId=made-up.apps.example", "--Google:ClientSecret=made-up-secret"];

    /// <summary>What would have gone to the push services.</summary>
    public Recorded Pushes { get; private init; } = new();

    private Arrangement(Services services, bool split, string database, string[] parts, string[] extra, string? keys = null) =>
        (this.services, this.split, this.database, this.parts, this.extra, this.keys, beside) = (services, split, database, parts, extra, keys ?? Directory.CreateTempSubdirectory("foyer-keys-").FullName, keys is not null);

    /// <summary>A second container of each, on the same database, with the same keys and the same world outside, at addresses of its own. Dispose of it first.</summary>
    public async Task<Arrangement> BesideAsync()
    {
        var a = new Arrangement(services, split, database, parts, extra, keys) { catalogue = catalogue, also = also, BetaFeatures = BetaFeatures, Outside = Outside, Weather = Weather, Gateway = Gateway, Pushes = Pushes };
        foreach (var name in (string[])["foyer", .. parts]) a.ports[name] = Ports.Free();
        await Task.WhenAll((split ? (string[])["foyer", .. parts] : ["foyer"]).Select(a.StartOneAsync));
        return a;
    }

    public static Task<Arrangement> StartAsync(Services services, bool split, string[]? parts = null, params string[] extra) => StartAsync(services, split, parts, null, null, extra);

    /// <summary>Without the rounds that tell people what's due: a test that runs one itself isn't to be beaten to it.</summary>
    public static void NoRounds(IServiceCollection services)
    {
        foreach (var round in services.Where(s => s.ImplementationType?.Name is "NoticeWorker" or "NotificationWorker").ToList()) services.Remove(round);
    }

    /// <param name="also">What each server is given besides, such as a place for its log.</param>
    /// <param name="catalogue">Real parts instead of the stand-ins. Each server is given parts of its own.</param>
    public static async Task<Arrangement> StartAsync(Services services, bool split, string[]? parts, Func<IModule[]>? catalogue, Action<IServiceCollection>? also, params string[] extra) =>
        await StartOnAsync(await services.NewDatabaseAsync(), services, split, parts, catalogue, also, extra);

    /// <summary>On a database that already has something in it, as a deploy finds one.</summary>
    public static async Task<Arrangement> StartOnAsync(string database, Services services, bool split, string[]? parts, Func<IModule[]>? catalogue, Action<IServiceCollection>? also, params string[] extra)
    {
        var a = new Arrangement(services, split, database, parts ?? ["alpha", "beta"], extra) { catalogue = catalogue, also = also };
        foreach (var name in (string[])["foyer", .. a.parts]) a.ports[name] = Ports.Free();
        // All at once, as containers would.
        await Task.WhenAll((split ? (string[])["foyer", .. a.parts] : ["foyer"]).Select(a.StartOneAsync));
        // The front writes down what its files say, such as that there's a gateway for Lumen. A part that started sooner has it at its next look, two seconds later at most.
        using var home = a.InItsHome();
        if (split) foreach (var part in a.parts) await a.Of(part).Services.GetRequiredService<HouseholdSettings>().TakeUpAsync(CancellationToken.None);
        return a;
    }

    /// <summary>Starts a part's own server; whole, there's only the one.</summary>
    public async Task StartOneAsync(string name)
    {
        var modules = split ? name : string.Join(',', (string[])["foyer", .. parts]);
        var app = FoyerApp.Create(
        [
            "--environment=Testing", $"--urls=http://127.0.0.1:{ports[name]};http://[::1]:{ports[name]}", $"--Self:BaseUrl=http://127.0.0.1:{ports[name]}/", $"--Self:FrontUrl=http://127.0.0.1:{ports["foyer"]}/", $"--Modules={modules}",
            .. split && name == "foyer" ? parts.Select(p => $"--Remote:{p}=http://127.0.0.1:{ports[p]}") : [],
            $"--ConnectionStrings:foyer={database}", $"--DataProtection:KeysPath={keys}", $"--Auth:Authority={services.Issuer}", "--Auth:RequireHttpsMetadata=false", "--Auth:AssistantScope=assistant", "--Microsoft365:Offered=true", "--Auth:Assistants:helper=Helper", "--Auth:Assistants:other=Other",
            // Home shows itself without a part that takes a second, and a busy machine's first answer can. What's about that second asks for it by name.
            "--Home:PartAnswer=5000",
            $"--Logging:LogLevel:Default={Environment.GetEnvironmentVariable("FOYER_TEST_LOG") ?? "None"}", .. extra,
        ], catalogue?.Invoke() ?? [new Alpha(), new Beta(BetaFeatures)], s =>
        {
            s.AddSingleton<IPushTransport>(Pushes);
            foreach (var client in (string[])["home-assistant", "microsoft-365", "google-calendar", "web-calendars"]) s.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler(() => Outside).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            s.AddHttpClient("weather").ConfigurePrimaryHttpMessageHandler(() => Weather).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            s.AddHttpClient("lumen-gateway").ConfigurePrimaryHttpMessageHandler(() => Gateway).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            also?.Invoke(s);
        });
        await app.StartFoyerAsync();
        lock (running) running[name] = app;
    }

    /// <summary>Stops a part's server as a deploy or a crash would leave it: gone. Only when split.</summary>
    public async Task StopOneAsync(string name)
    {
        await running[name].StopAsync();
        await running[name].DisposeAsync();
        running.Remove(name);
        await SettleAsync();
    }

    /// <summary>As long as something taken away can still hold in another container, and a little, as a timer may be early.</summary>
    public static Task SettleAsync() => Task.Delay(Foyer.Host.Parts.PartsStore.LagOf(new Chosen()) + TimeSpan.FromMilliseconds(50));

    /// <summary>A browser as far as cookies go, signed in through the provider. "child-robin" is a child, "norole-x" nobody.</summary>
    public async Task<HttpClient> SignInAsync(string username, string from = "/", HttpClient? on = null)
    {
        var browser = on ?? NewBrowser();
        var challenge = await browser.GetAsync(from);
        var authorize = challenge.Headers.Location ?? throw new InvalidOperationException($"No sign-in: {(int)challenge.StatusCode}");
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var login = await provider.PostAsync(authorize, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = username }));
        var signedIn = await browser.GetAsync(login.Headers.Location);
        if (signedIn.StatusCode != HttpStatusCode.Redirect) throw new InvalidOperationException($"The callback didn't sign in: {(int)signedIn.StatusCode}");
        return browser;
    }

    /// <summary>For what a test does itself that only a request or a job would: in the home there is.</summary>
    public IDisposable InItsHome() => CurrentHome.Be(Home);

    public Guid Home => running["foyer"].Services.GetRequiredService<Homes>().One;

    public HttpClient NewBrowser() => new(new Cookies()) { BaseAddress = Address };

    /// <summary>What an assistant called "helper" or "other" holds for the same person as <see cref="ApiAsync"/>'s.</summary>
    public Task<HttpClient> AssistantAsync(string scope, string client = "helper") => TokenAsync("assistant " + scope, client);

    /// <summary>An API client. Its role comes from the scope asked for: "parent" or "child".</summary>
    public Task<HttpClient> ApiAsync(string scope) => TokenAsync(scope, "tests");

    private async Task<HttpClient> TokenAsync(string scope, string client)
    {
        using var http = new HttpClient();
        var answer = await http.PostAsync(services.Issuer + "/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = client, ["client_secret"] = "unused", ["scope"] = "openid " + scope,
        }));
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        return new HttpClient { BaseAddress = Address, DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("access_token").GetString()) } };
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var app in running.Values)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        if (!beside) Directory.Delete(keys, true);
    }

    /// <summary>Keeps every cookie and sends them all. .NET's own jar won't send a Secure one over http, as a browser does to localhost.</summary>
    internal sealed class Cookies() : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        private readonly Dictionary<string, string> jar = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            // Many may be asked at once.
            lock (jar) if (jar.Count > 0) request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", jar.Select(c => $"{c.Key}={c.Value}")));
            var response = await base.SendAsync(request, ct);
            foreach (var set in response.Headers.TryGetValues("Set-Cookie", out var all) ? all : [])
            {
                var pair = set.Split(';')[0].Split('=', 2);
                lock (jar) if (pair[1].Length == 0) jar.Remove(pair[0]); else jar[pair[0]] = pair[1];
            }

            return response;
        }
    }
}

/// <summary>Stands in for the push services: keeps what would have been sent.</summary>
public sealed class Recorded : IPushTransport
{
    public System.Collections.Concurrent.ConcurrentQueue<(string Endpoint, Notice Notice)> Sent { get; } = new();
    /// <summary>How long each may wait for its phone.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Lives { get; } = new();

    public Task<PushOutcome> SendAsync(PushDeviceEntity device, Notice notice, ModuleInfo? from, string? key, TimeSpan timeToLive, bool urgent, CancellationToken ct)
    {
        Sent.Enqueue((device.Endpoint, notice));
        Lives.Enqueue(timeToLive);
        return Task.FromResult(PushOutcome.Delivered);
    }
}
