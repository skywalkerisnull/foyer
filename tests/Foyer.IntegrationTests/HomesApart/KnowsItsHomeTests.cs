using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests.HomesApart;

/// <summary>Every request and every call inside knows which home it's for, whole and split, and takes it from nowhere else (ADR-0028, step 2a of docs/design/homes-apart.md).</summary>
public sealed class KnowsItsHomeTests(Services services)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string[] Parts = ["mise", "prospera", "potager", "tablinum", "feeding"];

    /// <summary>A request as a server had it once its addresses and who's asking were known.</summary>
    private sealed record Had(string Server, string Address, string Path, Guid? Home, string? Said);

    private sealed class Seen
    {
        /// <summary>Every address is asked, but nothing is done there.</summary>
        public bool OnlyLook { get; init; }
        public ConcurrentQueue<Had> All { get; } = new();
        public ConcurrentQueue<Guid?> InHubs { get; } = new();
    }

    /// <summary>In place of what ASP.NET Core asks at every address that isn't left to anyone at all, and at those too.</summary>
    private sealed class Looks(IAuthorizationService rules, Seen seen, ModuleSet modules) : IPolicyEvaluator
    {
        private readonly PolicyEvaluator real = new(rules);

        public Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context)
        {
            seen.All.Enqueue(new(modules.IsFront ? "foyer" : modules.Here.Single().Info.Id, NameOf(context.GetEndpoint()), context.Request.Path, CurrentHome.IdOrNone, context.Request.Headers[OwnCall.Header]));
            return real.AuthenticateAsync(policy, context);
        }

        public Task<PolicyAuthorizationResult> AuthorizeAsync(AuthorizationPolicy policy, Microsoft.AspNetCore.Authentication.AuthenticateResult authenticated, HttpContext context, object? resource)
        {
            if (!seen.OnlyLook) return real.AuthorizeAsync(policy, authenticated, context, resource);
            // Passed on to the part's own container, which looks for itself.
            return Task.FromResult(PartGate.PartOf(context.Request.Path, modules) is { } part && modules.Remote.ContainsKey(part) ? PolicyAuthorizationResult.Success() : PolicyAuthorizationResult.Forbid());
        }
    }

    private sealed class InHub(Seen seen) : IHubFilter
    {
        public ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation, Func<HubInvocationContext, ValueTask<object?>> next)
        {
            seen.InHubs.Enqueue(CurrentHome.IdOrNone);
            return next(invocation);
        }
    }

    private Task<Arrangement> StartAsync(Seen seen, bool split, bool real, string[]? parts = null, TimeProvider? clock = null, params string[] extra) => Arrangement.StartAsync(services, split, real ? parts ?? Parts : null, real ? () =>
        [new Mise.Server.MiseModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule()] : null, s =>
    {
        s.AddSingleton(seen);
        s.AddTransient<IPolicyEvaluator, Looks>();
        s.AddSingleton<InHub>();
        s.Configure<HubOptions>(o => o.AddFilter<InHub>());
        if (clock is not null) s.AddSingleton(clock);
    }, [.. real ? Arrangement.WithLumen : [], .. extra]);

    private static List<RouteEndpoint> AddressesOf(WebApplication app) => [.. ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()];

    /// <summary>By what it says and not as itself: some are made afresh each time they're asked for.</summary>
    private static string NameOf(Endpoint? address) => address is RouteEndpoint at ? $"{string.Join(',', at.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])} {at.RoutePattern.RawText} ({at.DisplayName})" : "none";

    /// <summary>An address that leads there, with something of the kind it takes wherever it takes one.</summary>
    private static string Fill(RoutePattern pattern) => "/" + string.Join('/', pattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
    {
        RoutePatternLiteralPart literal => literal.Content,
        RoutePatternSeparatorPart separator => separator.Content,
        RoutePatternParameterPart one => one.ParameterPolicies.Select(c => c.Content).FirstOrDefault() switch
        {
            "guid" => "0199e000-0000-7000-8000-000000000009",
            "int" or "long" => "1",
            "bool" => "true",
            // One or another: the first.
            ['r', 'e', 'g', 'e', 'x', '(', '^', '(', .. var either] => either.Split('|')[0],
            _ => "x",
        },
        _ => "x",
    }))));

    [Theory, InlineData(false), InlineData(true)]
    public async Task Every_address_there_is_was_asked_and_had_the_home(bool split)
    {
        var seen = new Seen { OnlyLook = true };
        await using var foyer = await StartAsync(seen, split, real: true);
        var home = foyer.Home;
        using var word = foyer.InItsHome();
        // Nothing of ours, and refused before anything looks at it (Pipeline.IsInside).
        static bool Asked(RouteEndpoint e) => e.Metadata.GetMetadata<NoHomeAttribute>() is null && e.RoutePattern.RawText != "/_framework/opaque-redirect";
        var all = (split ? (string[])["foyer", .. Parts] : ["foyer"]).ToDictionary(s => s, s => AddressesOf(s == "foyer" ? foyer.Front : foyer.Of(s)));
        foreach (var (server, addresses) in all)
        {
            var app = server == "foyer" ? foyer.Front : foyer.Of(server);
            var ofNone = addresses.Where(e => e.Metadata.GetMetadata<NoHomeAttribute>() is not null).Select(e => e.RoutePattern.RawText);
            Assert.Equal(["/health/live", "/health/ready"], ofNone.Order(StringComparer.Ordinal));
            using var direct = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new(app.Urls.First(u => u.Contains("127.0.0.1", StringComparison.Ordinal))) };
            await Parallel.ForEachAsync(addresses.Where(Asked), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = Ct }, async (address, ct) =>
            {
                var path = Fill(address.RoutePattern);
                async Task<HttpStatusCode> AskAsync(Uri at, string? own)
                {
                    var unknown = address.DisplayName!.StartsWith("gRPC - Unimplemented", StringComparison.Ordinal);
                    using var request = new HttpRequestMessage(new(address.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.FirstOrDefault() ?? (unknown ? "POST" : "GET")), new Uri(at, path));
                    // Of the kind it takes, or it's another address that says it doesn't.
                    var kind = unknown ? "application/grpc" : address.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes.LastOrDefault() ?? "application/json";
                    if (request.Method != HttpMethod.Get) request.Content = new ByteArrayContent([]) { Headers = { ContentType = new(kind) } };
                    if (own is not null) request.Headers.Add(OwnCall.Header, own);
                    using var answer = await direct.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    return answer.StatusCode;
                }

                var throughFront = server == "foyer" || path.StartsWith($"/{server}/", StringComparison.Ordinal);
                await AskAsync(throughFront ? foyer.Address : direct.BaseAddress!, throughFront ? null : app.Services.GetRequiredService<OwnCall>().Word());
                if (server == "foyer") return;
                Assert.Equal((path, HttpStatusCode.NotFound), (path, await AskAsync(direct.BaseAddress!, null)));
            });
        }

        Assert.All(seen.All, h => Assert.Equal((h.Path, home), (h.Path, h.Home)));
        // In a part's own container nothing without one got as far as being looked at.
        Assert.All(seen.All.Where(h => h.Server != "foyer"), h => Assert.NotNull(h.Said));
        var had = seen.All.Select(h => (h.Server, h.Address)).ToHashSet();
        var missed = all.SelectMany(a => a.Value.Where(Asked).Select(e => (a.Key, NameOf(e)))).Distinct().Where(a => !had.Contains(a)).ToList();
        Assert.True(missed.Count == 0, $"{missed.Count} of {had.Count + missed.Count} weren't reached:\n" + string.Join('\n', missed.Take(60)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_home_given_from_outside_changes_nothing(bool split)
    {
        var seen = new Seen();
        await using var foyer = await StartAsync(seen, split, real: false);
        var (home, another) = (foyer.Home, Guid.CreateVersion7());
        using var alex = await foyer.SignInAsync("alex");
        using var parent = await foyer.ApiAsync("parent");
        string stolen;
        using (CurrentHome.Be(another)) stolen = new OwnCall(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TimeProvider.System).Word();
        async Task<(HttpStatusCode, string)> AskAsync(HttpClient who, string path, bool saying)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path + (saying ? $"?home={another}&household={another}&household_id={another}" : ""));
            foreach (var (name, value) in saying ? [(OwnCall.Header, stolen), (OwnCall.Header, another.ToString()), ("X-Foyer-Home", another.ToString()), ("X-Forwarded-Host", $"{another}.home.example"), (FrontProof.Header, "ba9876543210"), ("Cookie", $"home={another}")] : Array.Empty<(string, string)>())
                request.Headers.TryAddWithoutValidation(name, value);
            using var answer = await who.SendAsync(request, Ct);
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync(Ct));
        }

        foreach (var (who, path) in new[] { (parent, "/v1/people"), (parent, "/v1/parts"), (parent, "/alpha/v1/meals"), (parent, "/alpha/v1/notes"), (parent, "/beta/v1/costs") })
        {
            var usual = await AskAsync(who, path, false);
            Assert.Equal(HttpStatusCode.OK, usual.Item1);
            Assert.Equal(usual, await AskAsync(who, path, true));
        }

        foreach (var path in new[] { "/", "/alpha/plan", "/beta/", "/people" }) Assert.Equal((path, (await AskAsync(alex, path, false)).Item1), (path, (await AskAsync(alex, path, true)).Item1));
        // In a field, of a form and of a question.
        (await parent.PostAsJsonAsync("/v1/people", new { home = another, household_id = another, display_name = "Jo" }, Ct)).Dispose();
        (await alex.PostAsync("/alpha/notes/add", new FormUrlEncodedContent([new("home", another.ToString()), new("text", "x")]), Ct)).Dispose();
        Assert.All(seen.All, h => Assert.Equal((h.Path, home), (h.Path, h.Home)));

        // A word of ours that names a home that isn't here: no page, in either arrangement.
        using var _ = CurrentHome.Be(another);
        using var ours = new HttpRequestMessage(HttpMethod.Get, "/alpha/v1/meals") { Headers = { { OwnCall.Header, foyer.Front.Services.GetRequiredService<OwnCall>().Word() } } };
        Assert.Equal(HttpStatusCode.NotFound, (await parent.SendAsync(ours, Ct)).StatusCode);
    }

    /// <summary>A page's calls to its own API and to the parts, an assistant's tools, and what the front asks a part about people: each says the home it was asked in.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task What_foyer_asks_itself_says_the_home(bool split)
    {
        var seen = new Seen();
        await using var foyer = await StartAsync(seen, split, real: false);
        // The assistant's own person, before anyone else is here.
        using var person = await foyer.ApiAsync("parent");
        (await person.GetAsync("/v1/assistants", Ct)).EnsureSuccessStatusCode();
        using var alex = await foyer.SignInAsync("alex");
        var own = foyer.Front.Services.GetRequiredService<OwnCall>();
        async Task SaidAsync(Func<Task> doing, params string[] inside)
        {
            seen.All.Clear();
            await doing();
            foreach (var path in inside) Assert.True(seen.All.Any(h => h.Path == path && own.Home(h.Said) == foyer.Home), $"{path} wasn't asked with a home. There was: {string.Join(", ", seen.All.Select(h => h.Path))}");
            Assert.All(seen.All, h => Assert.Equal((h.Path, foyer.Home), (h.Path, h.Home)));
        }

        await SaidAsync(async () => (await alex.GetAsync("/", Ct)).EnsureSuccessStatusCode(), "/alpha/_parts/card", "/beta/_parts/card");
        await SaidAsync(async () => (await alex.GetAsync("/alpha/notes", Ct)).EnsureSuccessStatusCode(), "/alpha/v1/notes");
        await using var helper = await AssistantTests.ConnectAsync(foyer, "parent");
        await AssistantTests.LetAsync(helper, person, "alpha", false);
        await SaidAsync(async () => await helper.CallToolAsync("search_foyer", new Dictionary<string, object?> { ["words"] = "chicken" }, cancellationToken: Ct), "/alpha/_parts/search");
        if (!split) return;
        // The proof about people is for one home, and so is the call it goes with.
        var about = foyer.Front.Services.GetRequiredService<PartsAboutPeople>();
        using (foyer.InItsHome()) await SaidAsync(async () => Assert.All(await about.HoldsAsync(Guid.NewGuid(), Ct), a => Assert.NotNull(a.Answer)), "/_about-people/alpha", "/_about-people/beta");
        using (CurrentHome.Be(Guid.NewGuid())) Assert.All(await about.HoldsAsync(Guid.NewGuid(), Ct), a => Assert.Null(a.Answer));
    }

    /// <summary>A page of a part in a container of its own, and a round of its background work, begun by Foyer as it always is. The test has no home it could lend them, as most others do (TheirHome).</summary>
    [Theory]
    [InlineData("mise", "/mise/cook", "due notifications")]
    [InlineData("prospera", "/prospera/accounts", "bill reminders")]
    [InlineData("potager", "/potager/garden", "ready notices")]
    [InlineData("tablinum", "/tablinum/things", "upkeep reminders")]
    [InlineData("feeding", "/feeding/baby", "room readings")]
    [InlineData("home", "/people", "after-quiet")]
    public async Task A_part_says_its_home_itself_when_nobody_around_it_does(string part, string page, string job)
    {
        using var nobody = TheirHome.Nobody();
        // Of other tests' servers, running meanwhile, nothing is looked at.
        var (ours, rounds, seen) = (new object(), new ConcurrentQueue<(string Part, string Job, Guid? Home, string? Failed)>(), new Seen());
        BegunBy.Value = ours;
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == Telemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a =>
            {
                if (BegunBy.Value == ours) rounds.Enqueue(((string?)a.GetTagItem(Telemetry.PartTag) ?? "", a.OperationName, CurrentHome.IdOrNone, a.Status == ActivityStatusCode.Error ? a.StatusDescription ?? "failed" : null));
            },
        };
        ActivitySource.AddActivityListener(listener);
        // Feeding's only looks where there are sensors.
        await using var sensors = WebApplication.CreateSlimBuilder().Build();
        sensors.Urls.Add("http://127.0.0.1:0");
        sensors.MapGet("/get_livedata_info", () => Results.Text("""{"wh25":[{"intemp":"21.4","unit":"C","inhumi":"51%"}]}""", "application/json"));
        await sensors.StartAsync(Ct);

        await using var foyer = await StartAsync(seen, split: true, real: true, [part == "home" ? "tablinum" : part], new Hurried(), "--Ecowitt:Enabled=true", "--Ecowitt:BaseUrl=" + sensors.Urls.First());
        Assert.Null(CurrentHome.IdOrNone);
        if (part == "prospera")
        {
            // It starts closed.
            await using var data = Npgsql.NpgsqlDataSource.Create(foyer.Database);
            await using var open = data.CreateCommand("UPDATE home.parts SET let_in_only = false WHERE id = 'prospera'");
            Assert.Equal(1, await open.ExecuteNonQueryAsync(Ct));
            await Arrangement.SettleAsync();
        }

        using var alex = await foyer.SignInAsync("alex");
        seen.All.Clear();
        using (var answer = await alex.GetAsync(page, Ct)) Assert.True((int)answer.StatusCode < 400, $"{page} answered {(int)answer.StatusCode}.");
        Assert.Contains(seen.All, h => h.Server == (part == "home" ? "foyer" : part));
        Assert.All(seen.All, h => Assert.Equal((h.Path, foyer.Home), (h.Path, h.Home)));

        for (var i = 0; i < 300 && !rounds.Any(r => r.Part == part && r.Job == job); i++) await Task.Delay(100, Ct);
        Assert.Contains(rounds, r => r == (part, job, foyer.Home, null));
        // Looking after the store is the whole installation's, and in no home. What it does for a part is in one.
        Assert.All(rounds.Where(r => r.Part == part), r => Assert.Equal((r.Job, r.Job == Foyer.Host.Files.FilesWatch.Job ? (Guid?)null : foyer.Home), (r.Job, r.Home)));
        Assert.Null(CurrentHome.IdOrNone);
    }

    /// <summary>Goes along with what a test begins, and its servers' background work with that.</summary>
    private static readonly AsyncLocal<object?> BegunBy = new();

    /// <summary>The real time, but what's done every so often is done every second.</summary>
    private sealed class Hurried : TimeProvider
    {
        private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
        private static (TimeSpan Due, TimeSpan Period) Sooner(TimeSpan due, TimeSpan period) => period <= Second ? (due, period) : (due < Second ? due : Second, Second);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var (due, every) = Sooner(dueTime, period);
            return new Each(base.CreateTimer(callback, state, due, every));
        }

        private sealed class Each(ITimer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                var (due, every) = Sooner(dueTime, period);
                return timer.Change(due, every);
            }

            public void Dispose() => timer.Dispose();
            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }

    /// <summary>A live page is one long request, or many short ones, and hears and asks in the home it was opened in either way.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_live_page_is_in_a_home(bool split)
    {
        var seen = new Seen();
        await using var foyer = await StartAsync(seen, split, real: true);
        using var parent = await foyer.ApiAsync("parent");
        foreach (var way in new[] { HttpTransportType.WebSockets, HttpTransportType.LongPolling, HttpTransportType.ServerSentEvents })
        {
            await using var hub = new HubConnectionBuilder().WithUrl(new Uri(foyer.Address, "/mise/hubs/cook"), way, o => o.Headers["Authorization"] = parent.DefaultRequestHeaders.Authorization!.ToString()).Build();
            await hub.StartAsync(Ct);
            seen.InHubs.Clear();
            for (var i = 0; i < 3; i++) await hub.InvokeAsync<long>("WatchKitchen", Ct);
            Assert.Equal((way, 3), (way, seen.InHubs.Count(h => h == foyer.Home)));
        }
    }
}
