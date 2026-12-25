using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Testcontainers.PostgreSql;

namespace Prospera.EndToEndTests;

/// <summary>
/// The whole system as a browser sees it: Postgres and the mock OIDC provider in containers, the real
/// server on Kestrel, and Chromium driving it through the provider's login page.
/// </summary>
public sealed class E2eFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json")), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .Build();

    private readonly BrowserServer browserServer = new();

    private WebApplicationFactory<Program>? factory;
    private IPlaywright? playwright;
    /// <summary>Chromium.</summary>
    public IBrowser Browser { get; private set; } = null!;
    /// <summary>The engine of Safari. It keeps no Secure cookie from http://localhost, so it can't sign in by itself.</summary>
    public IBrowser WebKit { get; private set; } = null!;
    public string BaseUrl { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync(), browserServer.StartAsync());
        var port = FreePort();
        BaseUrl = $"http://localhost:{port}";
        var issuer = $"http://localhost:{oidc.GetMappedPublicPort(8080)}/prospera";

        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:prospera", postgres.GetConnectionString());
            b.UseSetting("Auth:Authority", issuer);
            b.UseSetting("Auth:RequireHttpsMetadata", "false");
            b.UseSetting("Api:BaseUrl", BaseUrl + "/");
            b.UseUrls(BaseUrl);
        });
        factory.UseKestrel();
        factory.StartServer();
        using (var probe = new HttpClient())
        {
            var addresses = factory.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses;
            try
            {
                (await probe.GetAsync(BaseUrl + "/health/live")).EnsureSuccessStatusCode();
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"Server not reachable at {BaseUrl}; listening on: {string.Join(", ", addresses ?? [])}", ex);
            }
        }

        playwright = await Playwright.CreateAsync();
        Browser = await browserServer.ConnectAsync(playwright.Chromium);
        WebKit = await browserServer.ConnectAsync(playwright.Webkit);
    }

    public async ValueTask DisposeAsync()
    {
        if (Browser is not null) await Browser.DisposeAsync();
        if (WebKit is not null) await WebKit.DisposeAsync();
        playwright?.Dispose();
        if (factory is not null) await factory.DisposeAsync();
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
        await browserServer.DisposeAsync();
    }

    /// <summary>
    /// A fresh browser context signed in through the provider's login page as <paramref name="username"/>, on the overview.
    /// Usernames starting "norole-" get no role. A first sign-in then says it is new, unless <paramref name="choose"/> is
    /// false, which stays on "Which of these is you?".
    /// </summary>
    public async Task<IPage> SignInAsync(
        string username, bool javaScript = true, int width = 1280, int height = 800, ColorScheme? colorScheme = null, bool choose = true)
    {
        var context = await Browser.NewContextAsync(new()
        {
            JavaScriptEnabled = javaScript,
            ViewportSize = new() { Width = width, Height = height },
            ColorScheme = colorScheme,
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(BaseUrl + "/");
        await page.FillAsync("input[name=username]", username);
        await page.ClickAsync("input[type=submit]");
        await page.WaitForURLAsync(url => url.StartsWith(BaseUrl + "/", StringComparison.Ordinal) && !url.Contains("/signin-oidc", StringComparison.Ordinal));
        if (choose && page.Url.StartsWith(BaseUrl + "/choose", StringComparison.Ordinal))
        {
            await page.GetByLabel("I'm new").CheckAsync();
            await page.ClickAsync("button:text-is('Continue')");
            await page.WaitForURLAsync(BaseUrl + "/");
        }

        return page;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

[CollectionDefinition(Name)]
public sealed class E2eCollection : ICollectionFixture<E2eFixture>
{
    public const string Name = "e2e";
}
