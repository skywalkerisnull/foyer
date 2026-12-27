using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Web;
using Testcontainers.PostgreSql;

namespace Prospera.IntegrationTests;

/// <summary>
/// Real infrastructure (ARCH-061): PostgreSQL and the mock OIDC provider in containers, the real
/// server in-process. Tokens come from the provider, validated by the real JWT handler.
/// The database is shared by the whole tier: a test uses subjects of its own (<see cref="NewSubject"/>).
/// </summary>
public sealed class ProsperaFixture : IAsyncLifetime
{
    /// <summary>A role for <see cref="ApiClientAsync"/>: a valid token that carries no role.</summary>
    public const string NoRole = "nobody";

    /// <summary>A role for <see cref="ApiClientAsync"/>: one of the household's children.</summary>
    public const string Child = "child";

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=300", "-c", "fsync=off").Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(AssistantDoor.ProviderWithAssistants(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json"))), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .Build();

    private readonly Dictionary<string, string> tokens = [];
    private ProsperaFactory? withAssistants;

    public ProsperaFactory Factory { get; private set; } = null!;

    /// <summary>The same household, with a way in for AI assistants that Foyer doesn't have (<see cref="AssistantDoor"/>).</summary>
    public ProsperaFactory WithAssistants => withAssistants ??= new(postgres.GetConnectionString(), Issuer, assistants: true);
    public string Issuer => $"http://{oidc.Hostname}:{oidc.GetMappedPublicPort(8080)}/foyer";

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync());
        Factory = new ProsperaFactory(postgres.GetConnectionString(), Issuer);
        _ = Factory.Server; // boot now: migrations run at startup
    }

    public async ValueTask DisposeAsync()
    {
        if (withAssistants is not null) await withAssistants.DisposeAsync();
        if (Factory is not null) await Factory.DisposeAsync();
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
    }

    /// <summary>Runs something against the database itself, for what the API can't set up or show.</summary>
    internal async Task<T> WithDatabaseAsync<T>(Func<Server.Data.ProsperaDbContext, Task<T>> work, ProsperaFactory? host = null)
    {
        await using var scope = (host ?? Factory).Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<Server.Data.ProsperaDbContext>());
    }

    /// <summary>The server on a new database of its own, for what depends on everything that is in it. Dispose it.</summary>
    /// <param name="today">The household's date there; the real one when left out.</param>
    /// <param name="assistants">Whether AI assistants get in, which Foyer has no way for.</param>
    /// <param name="now">The moment it is there, for what depends on where people are, in place of <paramref name="today"/>.</param>
    public ProsperaFactory OnNewDatabase(DateOnly? today = null, bool assistants = false, SetClock? now = null) => new(NewDatabase(), Issuer, today, assistants, now);

    /// <summary>How to connect to a new, empty database.</summary>
    public string NewDatabase()
    {
        var name = $"own_{Guid.NewGuid():N}";
        using var maintenance = new Npgsql.NpgsqlConnection(postgres.GetConnectionString());
        maintenance.Open();
        using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {name}", maintenance);
        create.ExecuteNonQuery();
        return new Npgsql.NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name }.ConnectionString;
    }

    /// <summary>Prospera's tables with none of the server's start-up, for a migration at a time: in a schema of their own, as the module has them.</summary>
    internal static async Task<Server.Data.ProsperaDbContext> TablesAsync(string connection)
    {
        await using (var database = Npgsql.NpgsqlDataSource.Create(connection))
        {
            await using var prepare = database.CreateCommand("CREATE SCHEMA IF NOT EXISTS prospera; CREATE EXTENSION IF NOT EXISTS btree_gist WITH SCHEMA public");
            await prepare.ExecuteNonQueryAsync();
        }

        var own = new Npgsql.NpgsqlConnectionStringBuilder(connection) { SearchPath = "prospera" }.ConnectionString;
        return new(new DbContextOptionsBuilder<Server.Data.ProsperaDbContext>().UseNpgsql(own, n => n.MigrationsHistoryTable("__EFMigrationsHistory", "prospera")).Options);
    }

    /// <summary>A client-credentials token whose claims the mock provider picks by <paramref name="scope"/>.</summary>
    public Task<string> AccessTokenAsync(string scope, string subject) => TokenAsync(scope, subject);

    /// <summary>The token an assistant of this person's gets. They are linked by the same name as with <see cref="ApiClientAsync(string?, string)"/>.</summary>
    public Task<string> AssistantTokenAsync(string subject) => TokenAsync(AssistantDoor.TokenScope, subject);

    /// <summary>A sign-in no other test uses.</summary>
    public static string NewSubject(string name = "alex") => $"{name}-{Guid.NewGuid():N}";

    /// <summary>
    /// An API client whose token's <c>sub</c> and <c>name</c> are <paramref name="subject"/>. The role is
    /// <see cref="ProsperaRoles.Member"/> or <see cref="NoRole"/>; null sends no token.
    /// </summary>
    public Task<HttpClient> ApiClientAsync(string? role, string subject = "alex") => ApiClientAsync(Factory, role, subject);

    /// <summary>The same, for another host.</summary>
    public async Task<HttpClient> ApiClientAsync(WebApplicationFactory<Program> factory, string? role, string subject)
    {
        // A whole address, as everything here has, starts from the root all the same. The pages' own client is given the rest of one.
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost/prospera/") });
        if (role is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(role, subject));
        }

        return client;
    }

    /// <summary>
    /// A browser-like client signed in to the pages (cookie session) as <paramref name="username"/>, through the real
    /// code + PKCE sign-in against the mock provider. A username starting "norole-" gets no role, and "child-" a child's. The same name given to
    /// <see cref="ApiClientAsync"/> is the same sign-in. Redirects aren't followed. The sign-in is linked to a person of its own
    /// name, unless it already has one, has no role, or <paramref name="link"/> is false.
    /// </summary>
    public async Task<HttpClient> PageClientAsync(string username, bool link = true)
    {
        if (link && !username.StartsWith("norole-", StringComparison.Ordinal)) await LinkAsync(username);
        return await PageClientAsync(Factory, username);
    }

    /// <summary>Links a sign-in to a new person of its own name, unless it already has a person.</summary>
    public async Task<Person> LinkAsync(string username)
    {
        using var api = await ApiClientAsync(ProsperaRoles.Member, username);
        return (await api.CallAsync<GetMeResponse>(HttpMethod.Get, "/prospera/v1/me")).Person
            ?? await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = username });
    }

    /// <summary>A page client of another host, such as one with a clock of its own. It links nobody: see <see cref="LinkAsync"/>.</summary>
    public static async Task<HttpClient> PageClientAsync(WebApplicationFactory<Program> factory, string username)
    {
        // https, so the Secure session and correlation cookies are kept and sent back.
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        await CompleteSignInAsync(client, await client.GetAsync("/prospera/overview"), username);
        return client;
    }

    /// <summary>Follows a page's redirect to the provider, signs in there, and returns the callback's answer.</summary>
    public static async Task<HttpResponseMessage> CompleteSignInAsync(HttpClient client, HttpResponseMessage challenge, string username)
    {
        var authorize = challenge.Headers.Location ?? throw new InvalidOperationException($"No sign-in redirect: {(int)challenge.StatusCode}");
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var login = await provider.PostAsync(authorize, new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = username }));
        var callback = login.Headers.Location ?? throw new InvalidOperationException($"The provider didn't sign in: {(int)login.StatusCode}");
        var signedIn = await client.GetAsync(callback.PathAndQuery);
        if (signedIn.Headers.Location is null) throw new InvalidOperationException($"The callback didn't sign in: {(int)signedIn.StatusCode}");
        return signedIn;
    }

    // The mock provider maps the scope to a role; for these, sub and name come from the client id.
    private async Task<string> TokenAsync(string scope, string subject)
    {
        if (scope == ProsperaRoles.Member) scope = "person";
        else if (scope == Child) scope = "kidperson";
        var cacheKey = $"{scope}|{subject}";
        if (tokens.TryGetValue(cacheKey, out var cached)) return cached;
        using var http = new HttpClient();
        var response = await http.PostAsync($"{Issuer}/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = subject,
            ["client_secret"] = "unused",
            ["scope"] = $"openid {scope}",
        }));
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return tokens[cacheKey] = json.RootElement.GetProperty("access_token").GetString()!;
    }
}

/// <summary>A clock that is wherever a test puts it.</summary>
public sealed class SetClock(string now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse(now, global::System.Globalization.CultureInfo.InvariantCulture);
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <param name="today">The household's date; the real one when left out. Sign-ins always go by the real time.</param>
public sealed class ProsperaFactory(string connectionString, string issuer, DateOnly? today = null, bool assistants = false, SetClock? now = null) : WebApplicationFactory<Program>
{
    /// <summary>The message of the failure <c>/_test/fail</c> throws: it must never reach a page or a log.</summary>
    public const string FailureSecret = "kaboom-internal-detail";

    /// <summary>Everything the server logged, as formatted text with any exception.</summary>
    public LogCapture Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:foyer", connectionString);
        builder.UseSetting("Auth:Authority", issuer);
        builder.UseSetting("Auth:RequireHttpsMetadata", "false");
        foreach (var (key, value) in AssistantDoor.Settings) builder.UseSetting(key, value);
        builder.ConfigureLogging(l => l.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            Foyer.Tests.ProsperaOpen.OpenProsperaToAdults(services);
            // The web front end reaches the API over HTTP; in-process, that's the test server.
            services.AddHttpClient<ProsperaApiClient>(c => c.BaseAddress = new Uri("http://localhost/prospera/"))
                .ConfigurePrimaryHttpMessageHandler(sp => ((TestServer)sp.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()).CreateHandler());
            services.AddSingleton<IStartupFilter, FailingRouteFilter>();
            if (assistants) services.AddAssistantDoor();
            if (now is not null) services.AddSingleton(sp => new Server.Infrastructure.HouseholdClock(now, sp.GetRequiredService<Foyer.IZones>()));
            else if (today is { } day)
            {
                services.AddSingleton(sp => new Server.Infrastructure.HouseholdClock(new Noon(day), sp.GetRequiredService<Foyer.IZones>()));
            }
        });
    }

    /// <summary>Midday in Sydney's winter time, which is the same date there all year.</summary>
    private sealed class Noon(DateOnly day) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(day, new TimeOnly(2, 0), TimeSpan.Zero);
    }

    /// <summary>
    /// Adds <c>/_test/fail</c>, which throws, to the end of the pipeline (after the app's endpoints, so it only runs for
    /// a request no endpoint takes): the stand-in for any page or form post that fails.
    /// </summary>
    private sealed class FailingRouteFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use((HttpContext context, RequestDelegate rest) =>
                context.Request.Path == "/_test/fail" ? throw new InvalidOperationException(FailureSecret) : rest(context));
        };
    }
}

/// <summary>Keeps what is logged, so a test can check what isn't in it.</summary>
public sealed class LogCapture : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> lines = new();

    public IReadOnlyList<string> Lines => [.. lines];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, lines);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}

[CollectionDefinition(Name)]
public sealed class ProsperaCollection : ICollectionFixture<ProsperaFixture>
{
    public const string Name = "prospera";
}

/// <summary>
/// The demo data tool's tests, beside the rest of the tier instead of after it: they are its slowest, and each has a database
/// of its own. They get containers of their own too.
/// </summary>
[CollectionDefinition(Name)]
public sealed class DemoDataCollection : ICollectionFixture<ProsperaFixture>
{
    public const string Name = "prospera demo data";
}
