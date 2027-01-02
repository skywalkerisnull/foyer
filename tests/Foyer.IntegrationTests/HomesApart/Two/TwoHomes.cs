using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Foyer.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>What keeps the homes apart while it's tried. Each has to do by itself, so the other is off.</summary>
public enum Guard
{
    /// <summary>EF Core's filter. Foyer asks as the owner of the tables, whom no policy holds.</summary>
    Filter,

    /// <summary>PostgreSQL's policies (step 10). Foyer asks as a user of its own, and EF Core adds nothing.</summary>
    Policies,

    /// <summary>Nothing does, so that it's known that these tests would find it.</summary>
    Neither,
}

/// <summary>
/// One Foyer with two homes in it that look alike, and beside it another with only the first. Alex is an adult in the first home and a child in the second. Everything is asked for the first home; the
/// second's rows are marked (<see cref="Theirs"/>), and PostgreSQL itself writes down who changes one.
/// </summary>
public abstract class TwoHomes(Services services, Guard guard) : IAsyncLifetime
{
    private readonly HeardLog log = new();
    private ActivityListener traces = null!;
    private NpgsqlDataSource owner = null!;

    public Guard Guard => guard;
    public string Issuer => services.Issuer;
    public Arrangement Foyer { get; private set; } = null!;

    /// <summary>The same home in a Foyer where the other has nothing: what every answer should be.</summary>
    public Arrangement Alone { get; private set; } = null!;

    public Guid First { get; private set; }
    public Guid Other { get; private set; }
    public Rows Rows { get; private set; } = null!;
    public Own Own { get; private set; } = null!;

    /// <summary>Ids that are the same in every home: the program has them written in it, or they're of what no home owns.</summary>
    public IReadOnlySet<string> Same { get; private set; } = null!;

    /// <summary>The other home's words in a log or a trace, while it was written for the first or for none.</summary>
    public ConcurrentQueue<string> Said { get; } = new();

    /// <summary>What went wrong inside, for whoever reads why a test failed.</summary>
    public ConcurrentQueue<string> Failed => log.Failed;

    public async ValueTask InitializeAsync()
    {
        (Foyer, First, Other, owner) = await StartAsync(true);
        (Alone, _, _, var alone) = await StartAsync(false);
        await alone.DisposeAsync();
        traces = new()
        {
            ShouldListenTo = _ => true, Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (CurrentHome.IdOrNone == Other) return;
                foreach (var found in Theirs.FoundIn(string.Join('\n', a.TagObjects.Select(t => $"{t.Key}={t.Value}").Append(a.DisplayName))).Where(f => f.Contains(Theirs.Mark, StringComparison.OrdinalIgnoreCase))) Said.Enqueue($"trace {a.OperationName}: {found}");
            },
        };
        ActivitySource.AddActivityListener(traces);
    }

    private async Task<(Arrangement, Guid, Guid, NpgsqlDataSource)> StartAsync(bool both)
    {
        var ct = TestContext.Current.CancellationToken;
        var (database, settings) = await MadeUpHome.CopyAsync(services);
        var data = NpgsqlDataSource.Create(database);
        var rows = await Rows.OfAsync(data);
        var asked = guard == Guard.Policies ? await PoliciesAsync(data, rows, ct) : database;
        var foyer = await Arrangement.StartOnAsync(asked, services, split: false, MadeUpHome.Parts, MadeUpHome.Real, s =>
        {
            Arrangement.NoRounds(s);
            s.AddSingleton<IHttpMessageHandlerBuilderFilter>(new NobodyOutside());
            s.AddSingleton<ILoggerProvider>(log);
            log.Heard ??= line => { if (CurrentHome.IdOrNone != Other) Said.Enqueue("log " + line); };
            if (guard != Guard.Filter) WithoutFilter(s);
        }, [.. settings, "--Logging:LogLevel:Default=Information"]);
        var (first, other) = (foyer.Home, await SecondHome.BeginAsync(foyer, "Another", ct, database));
        if (both)
        {
            Same = await SameAsync(data, rows);
            Rows = rows;
            Own = await Own.OfAsync(rows, first);
            var untold = await rows.PlantAsync(first, other, Same, ct);
            await DoAsync(data, $"UPDATE home.people SET role = 2, signed_in_as_adult = false WHERE household_id = '{other}' AND name = 'Alex'; UPDATE home.memberships SET kind = (SELECT max(kind) FROM home.memberships) WHERE household_id = '{other}'");
            await WatchAsync(data, rows, first, other, ct);
            Assert.True(untold.Count <= 40, "Nothing of the other home's could be told in: " + string.Join(", ", untold));
        }

        return (foyer, first, other, data);
    }

    private static async Task DoAsync(NpgsqlDataSource data, string sql)
    {
        await using var command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>What step 10 will make: a user that owns nothing, and on each table of a home's that only the home that's asking has its rows.</summary>
    private static async Task<string> PoliciesAsync(NpgsqlDataSource data, Rows rows, CancellationToken ct)
    {
        var said = new NpgsqlConnectionStringBuilder(data.ConnectionString);
        var user = "app_" + said.Database;
        var policies = string.Concat(rows.Tables.Select(t => $"""
            ALTER TABLE {Rows.Quoted(t)} ENABLE ROW LEVEL SECURITY;
            CREATE POLICY home ON {Rows.Quoted(t)} USING ({Catalogue.Home} = (SELECT nullif(current_setting('{SaysTheHome.Setting}', true), '')::uuid));

            """));
        var schemas = Found.Schemas.Trim('(', ')').Replace("'", "", StringComparison.Ordinal);
        await using var make = data.CreateCommand($"""
            CREATE ROLE {user} LOGIN PASSWORD 'made-up';
            GRANT CREATE ON DATABASE {said.Database} TO {user};
            GRANT ALL ON SCHEMA {schemas}, public TO {user};
            GRANT ALL ON ALL TABLES IN SCHEMA {schemas} TO {user};
            GRANT ALL ON ALL SEQUENCES IN SCHEMA {schemas} TO {user};
            {policies}
            """);
        await make.ExecuteNonQueryAsync(ct);
        return new NpgsqlConnectionStringBuilder(data.ConnectionString) { Username = user, Password = "made-up" }.ConnectionString;
    }

    /// <summary>Written down by PostgreSQL: each change to a row of the other home's that was made while the first was asking, or nobody.</summary>
    private static async Task WatchAsync(NpgsqlDataSource data, Rows rows, Guid first, Guid other, CancellationToken ct)
    {
        await using var watch = data.CreateCommand($"""
            CREATE SCHEMA watched;
            CREATE TABLE watched.touched (n bigint GENERATED ALWAYS AS IDENTITY, what text, how text, home text, asked text);
            CREATE FUNCTION watched.touch() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $f$
            BEGIN
                IF '{other}' IN (to_jsonb(OLD) ->> '{Catalogue.Home}', to_jsonb(NEW) ->> '{Catalogue.Home}') AND coalesce(current_setting('{SaysTheHome.Setting}', true), '') <> '{other}' THEN
                    INSERT INTO watched.touched (what, how, home, asked) VALUES (TG_TABLE_SCHEMA || '.' || TG_TABLE_NAME, TG_OP, current_setting('{SaysTheHome.Setting}', true), left(current_query(), 400));
                ELSIF TG_OP <> 'DELETE' AND to_jsonb(NEW) ->> '{Catalogue.Home}' = '{first}' AND to_jsonb(NEW)::text ~* '{OfTheirs}' AND NOT (TG_OP = 'UPDATE' AND to_jsonb(OLD)::text ~* '{OfTheirs}') THEN
                    INSERT INTO watched.touched (what, how, home, asked) VALUES (TG_TABLE_SCHEMA || '.' || TG_TABLE_NAME, TG_OP || ' of something of theirs', '{first}', left(to_jsonb(NEW)::text, 400));
                END IF;
                RETURN NULL;
            END $f$;
            {string.Concat(rows.Tables.Select(t => $"CREATE TRIGGER watched AFTER INSERT OR UPDATE OR DELETE ON {Rows.Quoted(t)} FOR EACH ROW EXECUTE FUNCTION watched.touch();\n"))}
            """);
        await watch.ExecuteNonQueryAsync(ct);
    }

    private const string OfTheirs = $"b0b0b0b0-|{Theirs.Mark}|\\m730[0-9]{{6}}\\M";

    /// <summary>What was done to the other home's rows since this was last asked, and what of the first home's has come to have something of the other's in it.</summary>
    public async Task<List<string>> TouchedAsync() =>
        [.. (await Catalogue.AskAsync(owner, "WITH gone AS (DELETE FROM watched.touched RETURNING *) SELECT what || ' ' || how || ' for ' || coalesce(nullif(home, ''), 'nobody') || ': ' || max(asked) FROM gone GROUP BY what, how, home ORDER BY 1")).Select(r => r[0])];

    public Task<List<string[]>> AskAsync(string sql) => Catalogue.AskAsync(owner, sql);

    private static async Task<HashSet<string>> SameAsync(NpgsqlDataSource data, Rows rows)
    {
        var same = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in Directory.EnumerateFiles(Path.Combine(Found.Root, "src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/Migrations/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal)))
            foreach (var id in Theirs.Id().Matches(await File.ReadAllTextAsync(source)).Select(m => m.Value)) same.Add(id.ToLowerInvariant());
        // What's the installation's may say who did a thing, and that's somebody's all the same.
        var homes = new HashSet<string>();
        foreach (var table in rows.Tables.Where(t => rows.ColumnsOf(t).Any(c => c is { Name: "id", Type: "uuid" }))) foreach (var row in await Catalogue.AskAsync(data, $"SELECT id FROM {Rows.Quoted(table)}")) homes.Add(row[0]);
        foreach (var table in rows.Catalogue.Tables.Except(rows.Tables))
            foreach (var row in await Catalogue.AskAsync(data, $"SELECT t::text FROM {Rows.Quoted(table)} t"))
                foreach (var id in Theirs.Id().Matches(row[0]).Select(m => m.Value.ToLowerInvariant()).Where(i => !homes.Contains(i))) same.Add(id);
        // The homes' own ids are changed for each other.
        foreach (var home in await Catalogue.AskAsync(data, "SELECT id FROM home.households")) same.Remove(home[0]);
        return same;
    }

    /// <summary>EF Core leaves the home's filter out of every question, as it would if somebody took it away.</summary>
    private static void WithoutFilter(IServiceCollection services)
    {
        var add = typeof(EntityFrameworkServiceCollectionExtensions).GetMethods().Single(m => m.Name == nameof(EntityFrameworkServiceCollectionExtensions.ConfigureDbContext) && m.GetParameters()[1].ParameterType.GetGenericArguments().Length == 1);
        Action<DbContextOptionsBuilder> without = o => o.AddInterceptors(NoHomeFilter.One);
        foreach (var context in services.Select(s => s.ServiceType).Where(t => t.IsSubclassOf(typeof(PartDbContext)) && !t.IsAbstract).Distinct().ToList()) add.MakeGenericMethod(context).Invoke(null, [services, without, ServiceLifetime.Singleton]);
    }

    private sealed class NoHomeFilter : IQueryExpressionInterceptor
    {
        // EF Core makes its own services again for each of these there is.
        public static readonly NoHomeFilter One = new();
        private static readonly MethodInfo Ignore = typeof(EntityFrameworkQueryableExtensions).GetMethods().Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters) && m.GetParameters().Length == 2);

        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData) => new AtTheRoots().Visit(queryExpression);

        private sealed class AtTheRoots : ExpressionVisitor
        {
            protected override Expression VisitExtension(Expression node) => node is EntityQueryRootExpression root
                ? Expression.Call(Ignore.MakeGenericMethod(root.EntityType.ClrType), root, Expression.Constant(new[] { global::Foyer.HomesApart.Filter }, typeof(IReadOnlyCollection<string>))) : base.VisitExtension(node);
        }
    }

    public Task<HttpClient> ApiAsync(Arrangement at, string who = "Alex") => TokenAsync(at, "openid person", who);

    public Task<HttpClient> AssistantAsync(Arrangement at, string who = "Alex") => TokenAsync(at, "openid assistantof", who);

    private async Task<HttpClient> TokenAsync(Arrangement at, string scope, string who)
    {
        using var http = new HttpClient();
        using var answer = await http.PostAsync(services.Issuer + "/token", new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = who, ["client_secret"] = "unused", ["scope"] = scope }));
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        return new(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = at.Address, DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("access_token").GetString()) } };
    }

    public async ValueTask DisposeAsync()
    {
        traces?.Dispose();
        if (Foyer is not null) await Foyer.DisposeAsync();
        if (Alone is not null) await Alone.DisposeAsync();
        if (owner is not null) await owner.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Foyer as these have it, asked for anything beyond this machine: there's nobody.</summary>
    private sealed class NobodyOutside : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            if (builder.PrimaryHandler.GetType().Assembly != typeof(NobodyOutside).Assembly && builder.PrimaryHandler.GetType().Assembly != typeof(StandIns.Alpha).Assembly) builder.AdditionalHandlers.Insert(0, new Here());
        };

        private sealed class Here : DelegatingHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                request.RequestUri!.IsLoopback ? base.SendAsync(request, cancellationToken) : throw new HttpRequestException("There's nobody outside.");
        }
    }

    private sealed class HeardLog : ILoggerProvider
    {
        public Action<string>? Heard { get; set; }
        public ConcurrentQueue<string> Failed { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose() { }

        private sealed class Logger(HeardLog of, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var line = formatter(state, exception) + exception;
                if (logLevel >= LogLevel.Error && !category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)) of.Failed.Enqueue($"{category}: {(line.Length > 1500 ? line[..1500] : line)}");
                // An id may be one it was asked with.
                if (line.Contains(Theirs.Mark, StringComparison.OrdinalIgnoreCase)) of.Heard?.Invoke($"{category}: {(line.Length > 300 ? line[..300] : line)}");
            }
        }
    }
}
