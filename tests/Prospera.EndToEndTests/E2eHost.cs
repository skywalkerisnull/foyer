using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Prospera.IntegrationTests;
using Prospera.Server.Infrastructure;

namespace Prospera.EndToEndTests;

/// <summary>Foyer on Kestrel, and browsers signed in to it through the provider's login page.</summary>
public sealed class E2eHost : IAsyncDisposable
{
    public const string Overview = "/prospera/overview";

    private readonly E2eFixture fixture;
    private readonly WebApplicationFactory<Program> factory;

    private readonly Noon noon;

    private E2eHost(E2eFixture fixture, WebApplicationFactory<Program> factory, string baseUrl, Noon noon) => (this.fixture, this.factory, BaseUrl, this.noon) = (fixture, factory, baseUrl, noon);

    public string BaseUrl { get; }

    /// <summary>Goes on to another date, where it was started on one.</summary>
    public void GoOnTo(DateOnly today) => noon.Day = today;

    /// <param name="today">The household's date; the real one when left out. Sign-ins always go by the real time.</param>
    /// <param name="feeds">The companies that read banks there, in place of the real ones (<see cref="InventedFeeds"/>).</param>
    internal static async Task<E2eHost> StartAsync(E2eFixture fixture, string database, DateOnly? today = null, IReadOnlyList<Prospera.Server.Feeds.IBankFeedProvider>? feeds = null)
    {
        var baseUrl = $"http://localhost:{Foyer.Tests.Ports.Free()}";
        var noon = new Noon { Day = today ?? default };
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:foyer", database);
            b.UseSetting("Auth:Authority", fixture.Issuer);
            b.UseSetting("Auth:RequireHttpsMetadata", "false");
            b.UseSetting("Self:BaseUrl", baseUrl + "/");
            b.UseUrls(baseUrl);
            b.ConfigureTestServices(s => Foyer.Tests.ProsperaOpen.OpenProsperaToAdults(s));
            if (today is null) return;
            b.UseSetting("Modules", "foyer,prospera"); // a new database is ready sooner
            foreach (var (key, value) in AssistantDoor.Settings) b.UseSetting(key, value);
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton(sp => new HouseholdClock(noon, sp.GetRequiredService<Foyer.IZones>()));
                s.AddAssistantDoor();
                if (feeds is not null) s.UseInventedFeeds(feeds);
            });
        });
        factory.UseKestrel();
        // Migrating a new database takes a while, and other tests are running.
        await Task.Run(factory.StartServer);
        using var probe = new HttpClient();
        (await probe.GetAsync(baseUrl + "/health/live")).EnsureSuccessStatusCode();
        return new(fixture, factory, baseUrl, noon);
    }

    public IServiceProvider Services => factory.Services;

    public ValueTask DisposeAsync() => factory.DisposeAsync();

    /// <summary>
    /// A fresh browser context signed in through the provider's login page as <paramref name="username"/>, on the overview.
    /// Usernames starting "norole-" get no role. A first sign-in then says it is new, unless <paramref name="choose"/> is
    /// false, which stays on "Which of these is you?".
    /// </summary>
    public async Task<IPage> SignInAsync(
        string username, bool javaScript = true, int width = 1280, int height = 800, ColorScheme? colorScheme = null, bool choose = true, bool touch = false)
    {
        var context = await fixture.Browser.NewContextAsync(new()
        {
            JavaScriptEnabled = javaScript,
            ViewportSize = new() { Width = width, Height = height },
            ColorScheme = colorScheme,
            HasTouch = touch,
            ServiceWorkers = ServiceWorkerPolicy.Block, // Playwright can't hold back what a service worker answers
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync(BaseUrl + Overview);
        await page.FillAsync("input[name=username]", username);
        await page.ClickAsync("input[type=submit]");
        await page.WaitForURLAsync(url => url.StartsWith(BaseUrl + "/", StringComparison.Ordinal) && !url.Contains("/signin-oidc", StringComparison.Ordinal));
        if (choose && page.Url.StartsWith(BaseUrl + "/prospera/choose", StringComparison.Ordinal))
        {
            await page.GetByLabel("I'm new").CheckAsync();
            await page.ClickAsync("button:text-is('Continue')");
            await page.WaitForURLAsync(BaseUrl + Overview);
        }

        return page;
    }

    /// <summary>A client of the API for the same sign-in, to set a scene without a browser.</summary>
    public Task<HttpClient> ApiAsync(string username) => ClientAsync(username, "person");

    /// <summary>Asks the MCP server as this person's assistant, by <see cref="AssistantDoor"/>.</summary>
    public async Task AskAsAssistantAsync(string username, string tool, string arguments = "{}")
    {
        using var client = await ClientAsync(username, AssistantDoor.TokenScope);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/prospera/mcp")
        {
            Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{ "name":"{{tool}}","arguments":{{arguments}} } }""", System.Text.Encoding.UTF8, "application/json"),
            Headers = { Accept = { new("application/json"), new("text/event-stream") } },
        };
        using var answer = await client.SendAsync(request);
        answer.EnsureSuccessStatusCode();
    }

    /// <summary>A client with the token of this person's assistant.</summary>
    public Task<HttpClient> AssistantAsync(string username) => ClientAsync(username, AssistantDoor.TokenScope);

    private async Task<HttpClient> ClientAsync(string username, string scope)
    {
        using var http = new HttpClient();
        using var response = await http.PostAsync($"{fixture.Issuer}/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = username, ["client_secret"] = "unused", ["scope"] = $"openid {scope}",
        }));
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var client = new HttpClient { BaseAddress = new(BaseUrl) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("access_token").GetString());
        return client;
    }

    /// <summary>Midday in Sydney's winter time, which is the same date there all year.</summary>
    private sealed class Noon : TimeProvider
    {
        public DateOnly Day { get; set; }
        public override DateTimeOffset GetUtcNow() => new(Day, new TimeOnly(2, 0), TimeSpan.Zero);
    }
}
