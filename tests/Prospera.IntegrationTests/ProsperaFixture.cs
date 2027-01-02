using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Internal;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Web;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Prospera.IntegrationTests.ProsperaContainers))]

namespace Prospera.IntegrationTests;

/// <summary>
/// Real infrastructure (ARCH-061): PostgreSQL and the mock OIDC provider in containers, one of each for the whole tier.
/// Every database is a copy of one that a server has started on, so that only the first of each date waits for every migration.
/// </summary>
public sealed class ProsperaContainers : IAsyncLifetime
{
    // Queries that run in parallel share memory, of which a container has 64 MB unless told otherwise. Without enough, PostgreSQL starts again and refuses everyone.
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=600", "-c", "fsync=off")
        .WithCreateParameterModifier(p => p.HostConfig!.ShmSize = 1L << 30).OnTestNetwork().Build();

    private readonly IContainer oidc = new ContainerBuilder("ghcr.io/navikt/mock-oauth2-server:8.1.0")
        .WithPortBinding(8080, true)
        .WithResourceMapping(AssistantDoor.ProviderWithAssistants(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "mock-oidc.json"))), FilePath.Of("/config/mock-oidc.json"))
        .WithEnvironment("JSON_CONFIG_PATH", "/config/mock-oidc.json")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPath("/isalive").ForPort(8080)))
        .OnTestNetwork().Build();

    // By the date it was there: a server's first start writes that down, as when the joint budget begins.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<string>> started = new();

    public string Issuer => $"http://{oidc.Hostname}:{oidc.GetMappedPublicPort(8080)}/foyer";

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), oidc.StartAsync());
        await Foyer.Tests.TheApp.MakeAsync(postgres.GetConnectionString());
    }

    public async ValueTask DisposeAsync()
    {
        await postgres.DisposeAsync();
        await oidc.DisposeAsync();
    }

    /// <summary>How to connect to a new, empty database.</summary>
    public string NewDatabase() => Create("");

    /// <summary>How to connect to a new database that is as a server left it that first started then: see <see cref="ProsperaFactory"/>.</summary>
    public string StartedDatabase(DateOnly? today = null, SetClock? now = null) =>
        Create($" TEMPLATE {started.GetOrAdd($"{now?.Now:O} {today:O}", _ => new(() => Start(today, now is null ? null : new(now.Now.ToString("O"))))).Value}");

    private string Start(DateOnly? today, SetClock? now)
    {
        var connection = NewDatabase();
        using (var server = new ProsperaFactory(connection, Issuer, today, now: now)) _ = server.Server;
        var name = new Npgsql.NpgsqlConnectionStringBuilder(connection).Database!;
        Run($"ALTER DATABASE {name} WITH ALLOW_CONNECTIONS false"); // a copy is refused while anyone is connected
        Run($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{name}'");
        return name;
    }

    private string Create(string from)
    {
        var name = $"own_{Guid.NewGuid():N}";
        Run($"CREATE DATABASE {name}{from}");
        return new Npgsql.NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name }.ConnectionString;
    }

    private void Run(string sql)
    {
        using var maintenance = new Npgsql.NpgsqlConnection(postgres.GetConnectionString());
        maintenance.Open();
        using var command = new Npgsql.NpgsqlCommand(sql, maintenance);
        command.ExecuteNonQuery();
    }
}

/// <summary>
/// The real server in-process. Tokens come from the provider, validated by the real JWT handler.
/// One for each class, with a database that its tests share: a test uses subjects of its own (<see cref="NewSubject"/>).
/// </summary>
public sealed class ProsperaFixture(ProsperaContainers containers) : IAsyncDisposable
{
    /// <summary>A role for <see cref="ApiClientAsync"/>: a valid token that carries no role.</summary>
    public const string NoRole = "nobody";

    /// <summary>A role for <see cref="ApiClientAsync"/>: one of the household's children.</summary>
    public const string Child = "child";

    private readonly Dictionary<string, string> tokens = [];
    private readonly string shared = containers.StartedDatabase();
    private ProsperaFactory? factory, withAssistants;

    /// <summary>Started once something asks for it: many classes only use databases of their tests' own.</summary>
    public ProsperaFactory Factory => factory ??= new(shared, Issuer) { Chosen = Chosen };

    /// <summary>A setting that the class's own server has other than usual. Before anything asks for the server.</summary>
    public (string Key, string Value)? Chosen { get; set; }

    /// <summary>The same household, where AI assistants may ask as often as a test does (<see cref="AssistantDoor"/>).</summary>
    public ProsperaFactory WithAssistants => withAssistants ??= new(shared, Issuer, assistants: true);
    public string Issuer => containers.Issuer;

    public async ValueTask DisposeAsync()
    {
        if (withAssistants is not null) await withAssistants.DisposeAsync();
        if (factory is not null) await factory.DisposeAsync();
    }

    /// <summary>Runs something against the database itself, as its owner, for what the API can't set up or show.</summary>
    internal async Task<T> WithDatabaseAsync<T>(Func<Server.Data.ProsperaDbContext, Task<T>> work, ProsperaFactory? host = null)
    {
        await using var scope = (host ?? Factory).Services.CreateAsyncScope();
        return await work(Foyer.Tests.TheApp.AsTheOwner(scope.ServiceProvider.GetRequiredService<Server.Data.ProsperaDbContext>(), scope.ServiceProvider, "prospera"));
    }

    /// <summary>Runs something with a context as a request is given it: Foyer's own user, and nothing asked yet, so what it may see can still be narrowed.</summary>
    internal async Task<T> AsARequestAsync<T>(Func<Server.Data.ProsperaDbContext, Task<T>> work, ProsperaFactory? host = null)
    {
        await using var scope = (host ?? Factory).Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<Server.Data.ProsperaDbContext>());
    }

    /// <summary>The server on a new database of its own, for what depends on everything that is in it. Dispose it.</summary>
    /// <param name="today">The household's date there; the real one when left out.</param>
    /// <param name="assistants">Whether AI assistants may ask as often as a test does.</param>
    /// <param name="now">The moment it is there, for what depends on where people are, in place of <paramref name="today"/>.</param>
    /// <param name="chosen">A setting that it has other than usual.</param>
    /// <param name="feedsGoByIt">Whether what is fetched is timed by <paramref name="now"/> as well.</param>
    /// <param name="feeds">The companies that read banks there, in place of the real ones.</param>
    public ProsperaFactory OnNewDatabase(DateOnly? today = null, bool assistants = false, SetClock? now = null, (string Key, string Value)? chosen = null, IReadOnlyList<Server.Feeds.IBankFeedProvider>? feeds = null, bool feedsGoByIt = false) =>
        new(containers.StartedDatabase(today, now), Issuer, today, assistants, now) { Chosen = chosen, Feeds = feeds, FeedsGoByIt = feedsGoByIt };

    /// <summary>How to connect to a new, empty database.</summary>
    public string NewDatabase() => containers.NewDatabase();

    /// <summary>Prospera's tables with none of the server's start-up, for a migration at a time: in a schema of their own, as the module has them. Foyer's own are all there, as they come first.</summary>
    internal static async Task<Server.Data.ProsperaDbContext> TablesAsync(string connection)
    {
        await using (var database = Npgsql.NpgsqlDataSource.Create(connection))
        {
            await using var prepare = database.CreateCommand("CREATE SCHEMA IF NOT EXISTS prospera; CREATE EXTENSION IF NOT EXISTS btree_gist WITH SCHEMA public");
            await prepare.ExecuteNonQueryAsync();
        }

        await using (var foyer = new Foyer.Host.Data.HomeDbContext(new DbContextOptionsBuilder<Foyer.Host.Data.HomeDbContext>().UseNpgsql(connection, n => n.MigrationsHistoryTable("__migrations", "home")).Options)) await foyer.Database.MigrateAsync();
        var own = new Npgsql.NpgsqlConnectionStringBuilder(connection) { SearchPath = "prospera" }.ConnectionString;
        return new(new DbContextOptionsBuilder<Server.Data.ProsperaDbContext>().UseNpgsql(own, n => n.MigrationsHistoryTable("__EFMigrationsHistory", "prospera")).Options);
    }

    /// <summary>Puts the rest of a test in the home of <see cref="TablesAsync"/>'s tables, which shows its rows.</summary>
    internal static IDisposable InTheHomeOf(Server.Data.ProsperaDbContext db) => Foyer.CurrentHome.Be(db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM home.households").Single());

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
    /// <summary>The message of the failure <c>/test/fail</c> throws: it must never reach a page or a log.</summary>
    public const string FailureSecret = "kaboom-internal-detail";

    /// <summary>Everything the server logged, as formatted text with any exception.</summary>
    public LogCapture Logs { get; } = new();

    /// <summary>A setting that the household changed.</summary>
    public (string Key, string Value)? Chosen { get; init; }

    /// <summary>The companies that read banks, in place of the real ones (<see cref="InventedFeeds"/>).</summary>
    public IReadOnlyList<Server.Feeds.IBankFeedProvider>? Feeds { get; init; }

    /// <summary>
    /// Whether what is fetched is timed by the test's clock too, as it has one clock with the home's day outside of tests. Without it a fetch is written down at the real time, whatever day the home is told it is.
    /// </summary>
    public bool FeedsGoByIt { get; init; }

    /// <summary>Asks as the owner of the tables, as every Foyer did before its policies.</summary>
    public bool AsOneUser { get; init; }

    protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(builder).ThatSaysItsHome();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in AsOneUser ? [("ConnectionStrings:foyer", connectionString)] : Foyer.Tests.TheApp.Settings(connectionString)) builder.UseSetting(key, value);
        builder.UseSetting("Auth:Authority", issuer);
        builder.UseSetting("Auth:RequireHttpsMetadata", "false");
        // A page leaves a part out that takes a second, and on a busy machine the first answer can.
        builder.UseSetting("Home:PartAnswer", "5000");
        foreach (var (key, value) in AssistantDoor.Settings) builder.UseSetting(key, value);
        if (assistants)
        {
            // Every method there is gets asked for several times over in seconds, by one assistant and by nobody Foyer knows. That is more than either may usually ask for in a minute.
            builder.UseSetting("Home:RateAssistants", "3000");
            builder.UseSetting("Home:RateSignedOut", "3000");
        }

        if (Chosen is var (chosen, to)) builder.UseSetting(chosen, to);
        builder.ConfigureLogging(l => l.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            Foyer.Tests.ProsperaOpen.OpenProsperaToAdults(services);
            services.AddHostedService<Leaving>();
            // A client's connections are kept two minutes by a timer, and the server with them.
            services.ConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(o => o.HandlerLifetime = TimeSpan.FromSeconds(5));
            // The web front end reaches the API over HTTP; in-process, that's the test server.
            services.AddHttpClient<ProsperaApiClient>(c => c.BaseAddress = new Uri("http://localhost/prospera/"))
                .ConfigurePrimaryHttpMessageHandler(sp => ((TestServer)sp.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()).CreateHandler());
            services.AddSingleton<IStartupFilter, FailingRouteFilter>();
            // Tests ask more in a minute than an assistant may. One of them puts the limit back.
            if (assistants) services.AddSingleton(new Server.Mcp.AssistantLimit(100_000));
            if (Feeds is not null) services.UseInventedFeeds(Feeds);
            if (FeedsGoByIt && now is not null) services.UseFeedClock(now);
            if (now is not null) services.AddSingleton(sp => new Server.Infrastructure.HouseholdClock(now, sp.GetRequiredService<Foyer.IZones>()));
            else if (today is { } day)
            {
                services.AddSingleton(sp => new Server.Infrastructure.HouseholdClock(new Noon(day), sp.GetRequiredService<Foyer.IZones>()));
            }
        });
    }

    /// <summary>
    /// Lets go of a server when it is disposed. Starting one compiles some 1,700 small methods, which takes longer the more of them the
    /// process still has, and with a server for most tests that came to gigabytes, and a run that slowed to a crawl within minutes.
    /// Entity Framework keeps what it makes for a server for as long as the process runs. The rest would go, but too late to matter.
    /// </summary>
#pragma warning disable EF1001 // There is no public way to it. If an update changes it, the build or every test says so.
    private sealed class Leaving(IServiceProvider services) : IHostedService, IDisposable
    {
        private const int Many = 10;
        private static int left;

        private readonly HashSet<Npgsql.NpgsqlDataSource> used =
            [services.GetRequiredService<Npgsql.NpgsqlDataSource>(), .. services.GetKeyedServices<Npgsql.NpgsqlDataSource>(KeyedService.AnyKey)];

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose()
        {
            var kept = (System.Collections.IDictionary)Kept(ServiceProviderCache.Instance);
            foreach (var options in kept.Keys.Cast<IDbContextOptions>())
            {
                if (options.FindExtension<NpgsqlOptionsExtension>()?.DataSource is Npgsql.NpgsqlDataSource source && used.Contains(source)) kept.Remove(options);
            }

            if (Interlocked.Increment(ref left) % Many != 0) return;
            GC.Collect();
            GC.WaitForPendingFinalizers(); // a compiled method goes with its finalizer
        }

        // It can only be cleared as a whole, which the servers of tests running beside this one would pay for.
        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_configurations")]
        private static extern ref System.Collections.Concurrent.ConcurrentDictionary<IDbContextOptions, (IServiceProvider ServiceProvider, IDictionary<string, string> DebugInfo)> Kept(ServiceProviderCache cache);
    }
#pragma warning restore EF1001

    /// <summary>Midday in Sydney's winter time, which is the same date there all year.</summary>
    private sealed class Noon(DateOnly day) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(day, new TimeOnly(2, 0), TimeSpan.Zero);
    }

    /// <summary>
    /// Adds <c>/test/fail</c>, which throws, to the end of the pipeline (after the app's endpoints, so it only runs for
    /// a request no endpoint takes): the stand-in for any page or form post that fails.
    /// </summary>
    private sealed class FailingRouteFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use((HttpContext context, RequestDelegate rest) =>
                context.Request.Path == "/test/fail" ? throw new InvalidOperationException(FailureSecret) : rest(context));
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

/// <summary>Tests that say how long something may take: one at a time, once the rest are done.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimedCollection
{
    public const string Name = "prospera timed";
}
