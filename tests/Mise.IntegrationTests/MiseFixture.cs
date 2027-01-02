using System.Net.Http.Headers;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Foyer.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mise.Server.Web;
using Testcontainers.PostgreSql;

namespace Mise.IntegrationTests;

/// <summary>
/// Real infrastructure (ARCH-061): PostgreSQL and the mock OIDC provider in containers, the real
/// server in-process. Tokens come from the provider, validated by the real JWT handler.
/// </summary>
public sealed class MiseFixture : IAsyncLifetime
{
    // Many tests start a server of their own beside this one's, and each keeps its connections for a minute: 100 weren't enough.
    // What PostgreSQL counts of each database is in shared memory until it stops, and a container has 64 MB of that unless told otherwise. With too little, it starts again and refuses everyone.
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=300", "-c", "fsync=off")
        .WithCreateParameterModifier(p => p.HostConfig!.ShmSize = 1L << 30).OnTestNetwork().Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json")), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .OnTestNetwork().Build();

    private readonly Dictionary<string, string> tokens = [];
    public MiseFactory Factory { get; private set; } = null!;

    /// <summary>Every push the server sent, instead of a push service.</summary>
    public RecordingPushTransport Pushes => Factory.Pushes;
    public string Issuer => $"http://{oidc.Hostname}:{oidc.GetMappedPublicPort(8080)}/foyer";

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync());
        Factory = new MiseFactory(postgres.GetConnectionString(), Issuer);
        _ = Factory.Server; // boot now: migrations run at startup
    }

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
    }

    /// <summary>Says why, before tests of who's eating start failing for no reason anyone can see.</summary>
    private async Task CheckRoomAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var people = await scope.ServiceProvider.GetRequiredService<Mise.Server.Data.MiseDbContext>().People.CountAsync();
        Assert.True(people < 90, $"{people} people in one test household, and servings stop at 100. Move a class to another MiseCollection, or add one.");
    }

    /// <summary>An API client carrying a token whose role is chosen by scope: parent, child or nobody.</summary>
    public async Task<HttpClient> ApiClientAsync(string? role)
    {
        await CheckRoomAsync();
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (role is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(role));
        }

        return client;
    }

    /// <summary>
    /// An API client signed in as a sign-in of its own: the token's <c>sub</c> and <c>name</c> are
    /// <paramref name="subject"/>, its role "parent" or "child".
    /// </summary>
    public async Task<HttpClient> ApiClientAsync(string role, string subject)
    {
        var scope = role switch
        {
            "parent" => "person",
            "child" => "kidperson",
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "A sign-in is a parent or a child."),
        };
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(scope, subject));
        return client;
    }

    /// <summary>
    /// A browser-like client signed in to the pages (cookie session) as <paramref name="username"/>, through the real
    /// code + PKCE sign-in against the mock provider. A username starting "child-" signs in as a child.
    /// </summary>
    public async Task<HttpClient> PageClientAsync(string username, WebApplicationFactory<Program>? on = null)
    {
        // https, so the Secure session and correlation cookies are kept and sent back.
        var client = (on ?? Factory).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var challenge = await client.GetAsync("/mise/plan");
        var authorize = challenge.Headers.Location ?? throw new InvalidOperationException($"No sign-in redirect: {(int)challenge.StatusCode}");
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var login = await provider.PostAsync(authorize, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = username }));
        var callback = login.Headers.Location ?? throw new InvalidOperationException($"The provider didn't sign in: {(int)login.StatusCode}");
        var signedIn = await client.GetAsync(callback.PathAndQuery);
        if (signedIn.Headers.Location is null) throw new InvalidOperationException($"The callback didn't sign in: {(int)signedIn.StatusCode}");
        return client;
    }

    public string Database => postgres.GetConnectionString();

    /// <summary>An assistant of the same person as <see cref="ApiClientAsync(string)"/>'s, let look and change everywhere.</summary>
    public async Task<HttpClient> AssistantAsync(string role)
    {
        using var person = await ApiClientAsync(role);
        (await person.GetAsync("/v1/assistants")).EnsureSuccessStatusCode();
        await using (var data = Npgsql.NpgsqlDataSource.Create(postgres.GetConnectionString()))
        await using (var grant = data.CreateCommand("INSERT INTO home.assistant_grants SELECT id, 'helper', p, true, NULL, now() FROM home.people, unnest(ARRAY['mise','home']) p WHERE subject = $1 ON CONFLICT DO NOTHING"))
        {
            grant.Parameters.Add(new Npgsql.NpgsqlParameter { Value = "test-" + role });
            await grant.ExecuteNonQueryAsync();
        }

        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync("assistant " + role, "helper"));
        return client;
    }

    /// <summary>A bearer token whose role is chosen by scope (parent or child), for clients that aren't an HttpClient.</summary>
    public Task<string> TokenForAsync(string role) => TokenAsync(role);

    /// <summary>An API client against a host with the Coles integration switched on (the "Coles" feature flag).</summary>
    public async Task<HttpClient> ColesEnabledApiClientAsync(string role, string store = "7")
    {
        var client = Factory.WithWebHostBuilder(b => b.UseSetting("Coles:Enabled", "true").UseSetting("Coles:PartnerHost", "partner").UseSetting("Coles:SearchPartner", "partner").UseSetting("Mise:ColesStore", store)
            // Never the real search from a test.
            .ConfigureTestServices(s => s.AddSingleton<Mise.Server.Coles.IProductSearch, CannedProductSearch>()))
            .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(role));
        return client;
    }

    // The mock provider maps the scope to roles; for the person scopes, sub and name come from the client id.
    private async Task<string> TokenAsync(string scope, string clientId = "mise-tests")
    {
        var cacheKey = $"{scope}|{clientId}";
        if (tokens.TryGetValue(cacheKey, out var cached)) return cached;
        using var http = new HttpClient();
        var response = await http.PostAsync($"{Issuer}/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = "unused",
            ["scope"] = $"openid {scope}",
        }));
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return tokens[cacheKey] = json.RootElement.GetProperty("access_token").GetString()!;
    }
}

public sealed class MiseFactory(string connectionString, string issuer) : WebApplicationFactory<Program>
{
    protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(builder).ThatSaysItsHome();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:foyer", connectionString);
        builder.UseSetting("Auth:Authority", issuer);
        builder.UseSetting("Auth:RequireHttpsMetadata", "false");
        // Where its own clients find it, below. What proves that Foyer is asking goes nowhere else.
        builder.UseSetting("Self:BaseUrl", "http://localhost/");
        // A page leaves a part out that takes a second, and on a busy machine the first answer can.
        builder.UseSetting("Home:PartAnswer", "5000");
        builder.UseSetting("Auth:AssistantScope", "assistant");
        builder.UseSetting("Auth:Assistants:helper", "Helper");
        builder.UseSetting("Files:Folder", Files);
        builder.ConfigureTestServices(services =>
        {
            // The web front end reaches the API over HTTP; in-process, that's the test server.
            services.AddHttpClient<MiseApiClient>(c => c.BaseAddress = new Uri("http://localhost/"))
                .ConfigurePrimaryHttpMessageHandler(() => Server.CreateHandler());
            // What Foyer asks each part, the same way.
            services.AddHttpClient<Foyer.Host.Parts.PartsGateway>().ConfigurePrimaryHttpMessageHandler(() => Server.CreateHandler());
            // Never a real push service from a test: pushes are recorded (NotificationApiTests reads them).
            services.AddSingleton<Foyer.Host.Notifications.IPushTransport>(Pushes);
            if (!Rounds) foreach (var round in services.Where(s => s.ImplementationType?.Name is "DueLoop" or "NotificationWorker").ToList()) services.Remove(round);
        });
    }

    /// <summary>What's done without being asked for. Off where a test takes tables away under it: the two would wait on each other.</summary>
    public bool Rounds { get; init; } = true;

    /// <summary>Where photos are kept.</summary>
    public string Files { get; } = Directory.CreateTempSubdirectory("mise-files-").FullName;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(Files)) Directory.Delete(Files, recursive: true);
    }

    /// <summary>Every push the server sent, instead of a push service.</summary>
    public RecordingPushTransport Pushes { get; } = new();
}

/// <summary>
/// Households the test classes share, each with a database of its own, running side by side. More than one, because every class adds people, and
/// "everyone home" can't be more than 100 servings.
/// </summary>
public static class MiseCollection
{
    public const string First = "mise-1";
    public const string Second = "mise-2";
    public const string Third = "mise-3";
}

[CollectionDefinition(MiseCollection.First)]
public sealed class FirstHousehold : ICollectionFixture<MiseFixture>;

[CollectionDefinition(MiseCollection.Second)]
public sealed class SecondHousehold : ICollectionFixture<MiseFixture>;

[CollectionDefinition(MiseCollection.Third)]
public sealed class ThirdHousehold : ICollectionFixture<MiseFixture>;

/// <summary>Knows cocoa powder; "down" isn't answering.</summary>
public sealed class CannedProductSearch : Mise.Server.Coles.IProductSearch
{
    public Task<IReadOnlyList<Mise.Server.Coles.FoundProduct>> SearchAsync(string words, CancellationToken ct) => words switch
    {
        "down" => throw new HttpRequestException("down"),
        "cocoa powder" => Task.FromResult<IReadOnlyList<Mise.Server.Coles.FoundProduct>>([
            new("99", "Coles", "Cocoa Powder Cake Mix", "Cake mix", 400, "g", 300),
            new("1838060", "Coles", "Cocoa Powder", "Cocoa powder", 0.25m, "kg", 500)]),
        _ => Task.FromResult<IReadOnlyList<Mise.Server.Coles.FoundProduct>>([]),
    };
}
