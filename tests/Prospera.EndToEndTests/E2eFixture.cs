using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Playwright;
using Npgsql;
using Prospera.IntegrationTests;
using Testcontainers.PostgreSql;

// One set of containers for the whole tier. Test classes run side by side, and the tests in a class one after another.
[assembly: AssemblyFixture(typeof(Prospera.EndToEndTests.E2eFixture))]

namespace Prospera.EndToEndTests;

/// <summary>
/// The whole system as a browser sees it: Postgres, the mock OIDC provider and the browsers in containers, and Foyer with
/// Prospera in it on Kestrel (<see cref="E2eHost"/>).
/// </summary>
public sealed class E2eFixture : IAsyncLifetime
{
    // Each scene has a server with connections of its own, and test classes run side by side: more than the usual 100 between them.
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=800", "-c", "fsync=off").Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(AssistantDoor.ProviderWithAssistants(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json"))), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .Build();

    private readonly BrowserServer browserServer = new();

    private IPlaywright? playwright;
    private E2eHost shared = null!;
    /// <summary>Chromium.</summary>
    public IBrowser Browser { get; private set; } = null!;
    /// <summary>The engine of Safari. It keeps no Secure cookie from http://localhost, so it can't sign in by itself.</summary>
    public IBrowser WebKit { get; private set; } = null!;
    /// <summary>The server that tests share: other tests' people are in the same household.</summary>
    public string BaseUrl => shared.BaseUrl;
    internal string Issuer => $"http://localhost:{oidc.GetMappedPublicPort(8080)}/foyer";

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync(), browserServer.StartAsync());
        await Foyer.Tests.TheApp.MakeAsync(postgres.GetConnectionString());
        playwright = await Playwright.CreateAsync();
        Browser = await browserServer.ConnectAsync(playwright.Chromium);
        WebKit = await browserServer.ConnectAsync(playwright.Webkit);
        shared = await E2eHost.StartAsync(this, postgres.GetConnectionString());
    }

    public async ValueTask DisposeAsync()
    {
        if (Browser is not null) await Browser.DisposeAsync();
        if (WebKit is not null) await WebKit.DisposeAsync();
        playwright?.Dispose();
        if (shared is not null) await shared.DisposeAsync();
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
        await browserServer.DisposeAsync();
    }

    /// <summary>A server on a household of its own, where the date is always <paramref name="today"/>. Dispose it.</summary>
    public async Task<E2eHost> OwnHostAsync(DateOnly today, IReadOnlyList<Prospera.Server.Feeds.IBankFeedProvider>? feeds = null)
    {
        var name = $"own_{Guid.NewGuid():N}";
        await using (var server = NpgsqlDataSource.Create(postgres.GetConnectionString()))
        {
            await using var create = server.CreateCommand($"CREATE DATABASE {name}");
            await create.ExecuteNonQueryAsync();
        }

        return await E2eHost.StartAsync(this, new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name, MaxPoolSize = 20 }.ConnectionString, today, feeds);
    }

    /// <inheritdoc cref="E2eHost.SignInAsync"/>
    public Task<IPage> SignInAsync(string username, bool javaScript = true, int width = 1280, int height = 800, ColorScheme? colorScheme = null, bool choose = true) =>
        shared.SignInAsync(username, javaScript, width, height, colorScheme, choose);
}
