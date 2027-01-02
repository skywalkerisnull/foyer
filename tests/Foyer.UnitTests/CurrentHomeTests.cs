using Foyer.Host;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Foyer.UnitTests;

/// <summary>Which home something is for: said once, carried inside, and never guessed (ADR-0028).</summary>
[Foyer.Tests.InNoHome]
public sealed class CurrentHomeTests
{
    private static readonly Guid Ours = Guid.Parse("0199e000-0000-7000-8000-000000000001"), Another = Guid.Parse("0199e000-0000-7000-8000-000000000002");
    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();
    private static readonly BuildId Here = new("0123456789ab");

    private static string WordFor(Guid home, IDataProtectionProvider? keys = null)
    {
        using var _ = CurrentHome.Be(home);
        return new OwnCall(keys ?? Keys, TimeProvider.System).Word();
    }

    [Fact]
    public async Task It_lasts_as_long_as_what_its_for_and_goes_along_with_it()
    {
        Assert.Null(CurrentHome.IdOrNone);
        Assert.Throws<InvalidOperationException>(() => CurrentHome.Id);
        using (CurrentHome.Be(Ours))
        {
            await Task.Yield();
            Assert.Equal(Ours, await Task.Run(() => CurrentHome.Id));
            using (CurrentHome.Be(Another)) Assert.Equal(Another, CurrentHome.Id);
            using (CurrentHome.None()) Assert.Null(CurrentHome.IdOrNone);
            Assert.Equal(Ours, CurrentHome.Id);
            // Two at once don't see each other's.
            await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
            {
                var mine = i % 2 == 0 ? Ours : Another;
                using var _ = CurrentHome.Be(mine);
                await Task.Delay(1);
                Assert.Equal(mine, CurrentHome.Id);
            }));
        }

        Assert.Null(CurrentHome.IdOrNone);
        Assert.Throws<ArgumentException>(() => CurrentHome.Be(Guid.Empty));
    }

    [Fact]
    public async Task A_call_inside_isnt_made_without_a_home()
    {
        var own = new OwnCall(Keys, TimeProvider.System);
        Assert.Throws<InvalidOperationException>(own.Word);
        Assert.Throws<InvalidOperationException>(() => new FrontProof(Keys, new UsedHere(), TimeProvider.System).Make("/a", []));
        Assert.Throws<InvalidOperationException>(() => new Foyer.Host.Models.ModelProof(Keys, new UsedHere(), TimeProvider.System).Make("/a", []));
        var sent = new List<string?>();
        using var client = new HttpMessageInvoker(new AccessTokenHandler(new HttpContextAccessor(), own) { InnerHandler = new Heard(sent) });
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(new(HttpMethod.Get, "http://inside/"), TestContext.Current.CancellationToken));
        Assert.Empty(sent);
        // One after another for two homes: what's kept of the last isn't used for the next.
        foreach (var home in new[] { Ours, Another, Ours })
        {
            using var _ = CurrentHome.Be(home);
            await client.SendAsync(new(HttpMethod.Get, "http://inside/"), TestContext.Current.CancellationToken);
            Assert.Equal(home, own.Home(sent[^1]));
        }
    }

    private sealed class Heard(List<string?> sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            sent.Add(request.Headers.TryGetValues(OwnCall.Header, out var all) ? string.Join(',', all) : null);
            return Task.FromResult(new HttpResponseMessage());
        }
    }

    [Fact]
    public async Task A_proof_for_one_home_is_none_in_another()
    {
        var (front, models) = (new FrontProof(Keys, new UsedHere(), TimeProvider.System), new Foyer.Host.Models.ModelProof(Keys, new UsedHere(), TimeProvider.System));
        string asked, question;
        using (CurrentHome.Be(Ours)) (asked, question) = (front.Make("/a", [1]), models.Make("/a", [1]));
        using (CurrentHome.Be(Another)) Assert.False(front.IsOne(asked) || await front.TakeAsync(asked, "/a", [1], TestContext.Current.CancellationToken) || models.IsOne(question) || await models.TakeAsync(question, "/a", [1], TestContext.Current.CancellationToken));
        Assert.False(front.IsOne(asked) || models.IsOne(question));
        using (CurrentHome.Be(Ours)) Assert.True(await front.TakeAsync(asked, "/a", [1], TestContext.Current.CancellationToken) && await models.TakeAsync(question, "/a", [1], TestContext.Current.CancellationToken));
        // As the version before made them, with no home in it.
        var old = $$"""{"Once":"{{Guid.NewGuid()}}","Of":"x","Until":"{{DateTimeOffset.UtcNow.AddSeconds(20):O}}"}""";
        using (CurrentHome.Be(Ours)) Assert.False(front.IsOne(Keys.CreateProtector("foyer.front-asks.v1").Protect(old)) || models.IsOne(Keys.CreateProtector("foyer.model-question.v1").Protect(old)));
    }

    private sealed class Job(TaskCompletionSource<(Guid?, Guid?)> saw) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var first = CurrentHome.IdOrNone;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1));
            await timer.WaitForNextTickAsync(stoppingToken);
            await timer.WaitForNextTickAsync(stoppingToken);
            saw.SetResult((first, CurrentHome.IdOrNone));
        }
    }

    /// <summary>What today's background jobs go by, until the loop says each one's home: they're begun in the one home there is, and stay in it. A request isn't (<see cref="HomeGate"/> tells each its own).</summary>
    [Fact]
    public async Task A_job_goes_on_in_the_home_it_was_begun_in_and_a_request_does_not()
    {
        var ct = TestContext.Current.CancellationToken;
        var saw = new TaskCompletionSource<(Guid?, Guid?)>();
        var builder = WebApplication.CreateSlimBuilder(["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=None"]);
        builder.Services.AddHostedService(_ => new Job(saw));
        await using var app = builder.Build();
        app.MapGet("/", () => CurrentHome.IdOrNone?.ToString() ?? "none");
        using (CurrentHome.Be(Ours)) await app.StartAsync(ct);
        Assert.Equal((Ours, Ours), await saw.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
        using var browser = new HttpClient { BaseAddress = new(app.Urls.First()) };
        Assert.Equal("none", await browser.GetStringAsync("/", ct));
    }

    private sealed class Asks : IModule
    {
        public static readonly Setting<int> OfAHome = Setting.Number("asks.home", null, "A home's", "What a home chose.", 3, 0, 9);
        public static readonly Setting<int> OfFoyer = Setting.Number("asks.foyer", null, "Foyer's", "What whoever runs Foyer chose.", 4, 0, 9) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform };
        public ModuleInfo Info { get; } = new("asks", "Asks", "", "list", "#fff", [], [], Settings: [OfAHome, OfFoyer]);
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }
        public void Map(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder routes) { }
    }

    /// <summary>Every way of asking for a setting: without a home there's no answer, however it's asked and whatever has been kept of an answer before. What's Foyer's own needs none.</summary>
    [Fact]
    public void A_setting_is_asked_for_in_a_home_or_not_at_all()
    {
        ISettings settings;
        var reader = new SettingsReader(new ModuleSet([new Asks()], new ConfigurationBuilder().Build()));
        settings = reader;
        using (CurrentHome.Be(Ours)) reader.TakeUp(new([new(Asks.OfAHome.Id, From.Household, null, "", new(Value: "5"))], new Dictionary<string, Guid>(), new(1, default)));
        Action[] asks =
        [
            () => settings.Get(Asks.OfAHome), () => settings.Get(Asks.OfAHome, Whom.Home), () => settings.Get(Asks.OfAHome, Whom.Person("alex")), () => settings.Get(Asks.OfAHome, Whom.For("child-1")),
            () => settings.Get(Asks.OfAHome, Whom.Asking(new DefaultHttpContext())), () => reader.Get(Asks.OfAHome, Guid.NewGuid()), () => reader.WorkNext(Asks.OfAHome), () => reader.Change(Asks.OfAHome, "6", null),
            () => Whom.Person(new System.Security.Claims.ClaimsPrincipal()),
        ];
        using (CurrentHome.Be(Ours))
        {
            foreach (var ask in asks) ask();
            Assert.Equal(5, settings.Get(Asks.OfAHome));
        }

        foreach (var ask in asks) Assert.Throws<InvalidOperationException>(ask);
        Assert.Equal((4, 4, 3), (settings.Get(Asks.OfFoyer), settings.Get(Asks.OfFoyer, Whom.Platform), settings.Get(Asks.OfAHome, Whom.Platform)));
        // Said in a home, it's that home's wherever it's asked.
        Whom said;
        using (CurrentHome.Be(Another)) said = Whom.Home;
        Assert.Equal(Another, said.HomeOf(Asks.OfAHome));
        using (CurrentHome.Be(Ours)) Assert.Equal((Another, Ours), (said.HomeOf(Asks.OfAHome), default(Whom).HomeOf(Asks.OfAHome)));
        Assert.Null(Whom.Platform.HomeOf(Asks.OfAHome));
    }

    /// <summary>
    /// Today's background jobs, and all else begun as Foyer starts, are in the one home by a line in StartFoyerAsync. With a second home they'd do the second's work in the first, and nothing would
    /// say so. So as long as Foyer begins anything in a home there, it can't be told of a second. To let it hold more, take that line out first, and then this test.
    /// </summary>
    [Fact]
    public void No_second_home_while_foyer_starts_in_the_one()
    {
        var starts = File.ReadAllText(Path.Combine(Root(), "src/Foyer.Host/FoyerApp.cs"));
        Assert.True(starts.Contains("Task StartFoyerAsync(", StringComparison.Ordinal), "StartFoyerAsync is somewhere else now: look for CurrentHome.Be there.");
        Assert.True(starts.Contains("CurrentHome.Be(", StringComparison.Ordinal), "Nothing is begun in the one home any more, so this test and A_second_home_stops_foyer_from_starting may go, and Foyer may hold a second.");
        var homes = new Homes();
        homes.Is(Ours);
        homes.Is(Ours);
        Assert.Throws<InvalidOperationException>(() => homes.Is(Another));
        Assert.Equal((Ours, false), (homes.One, homes.Has(Another)));
    }

    /// <summary>A home may be begun in a test that said so, and nowhere else. A request is for a home that's here, or for the first.</summary>
    [Fact]
    public async Task Only_a_test_can_begin_a_second()
    {
        var homes = new Homes();
        homes.Is(Ours);
        await using var nothing = new ServiceCollection().BuildServiceProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(() => homes.BeginAsync(nothing, "Another", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => homes.BeginPartsAsync(nothing, Another, TestContext.Current.CancellationToken));
        Assert.False(homes.Has(Another));

        homes.HoldMoreInTests(_ => Another);
        Assert.Equal(Ours, homes.For(new DefaultHttpContext().Request));
        await homes.BeginPartsAsync(nothing, Another, TestContext.Current.CancellationToken);
        Assert.Equal((true, Another, Ours), (homes.Has(Another), homes.For(new DefaultHttpContext().Request), homes.One));

        var src = Path.Combine(Root(), "src");
        Assert.Equal(["Homes.cs"], Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            && !f.Split(Path.DirectorySeparatorChar).Any(d => d is "obj" or "bin") && File.ReadAllText(f).Contains("HoldMoreInTests", StringComparison.Ordinal)).Select(Path.GetFileName));
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Foyer.slnx"))) at = at.Parent ?? throw new InvalidOperationException("Not in the repository.");
        return at.FullName;
    }

    /// <summary>The home it was given, or null where it was refused.</summary>
    private static async Task<Guid?> AskAsync(string modules, params (string Name, string Value)[] headers)
    {
        var homes = new Homes();
        homes.Is(Ours);
        var set = new ModuleSet([new Alpha(), new Beta()], new ConfigurationBuilder().AddInMemoryCollection([new("Modules", modules)]).Build());
        Guid? got = null;
        var gate = new HomeGate(_ => { got = CurrentHome.Id; return Task.CompletedTask; }, homes, new OwnCall(Keys, TimeProvider.System), set, Here);
        var context = new DefaultHttpContext();
        context.Request.QueryString = new("?home=" + Another);
        foreach (var (name, value) in headers) context.Request.Headers[name] = value;
        await gate.InvokeAsync(context);
        Assert.Equal(got is null ? 404 : 200, context.Response.StatusCode);
        Assert.Null(CurrentHome.IdOrNone);
        return got;
    }

    [Theory]
    [InlineData("foyer,alpha,beta")]
    [InlineData("foyer")]
    public async Task What_comes_to_the_front_from_outside_is_for_the_one_home_whatever_it_says(string modules)
    {
        Assert.Equal(Ours, await AskAsync(modules));
        foreach (var said in new[] { "", "yes", Another.ToString(), new string('A', 5000), WordFor(Another, new EphemeralDataProtectionProvider()), Keys.CreateProtector("foyer.own-call.v1").Protect("1 " + Another.ToString("N")) })
            Assert.Equal(Ours, await AskAsync(modules, (OwnCall.Header, said), ("X-Foyer-Home", Another.ToString()), ("X-Forwarded-Host", Another + ".home.example")));
    }

    [Theory]
    [InlineData("foyer")]
    [InlineData("alpha")]
    public async Task A_call_of_ours_is_for_the_home_it_says_and_that_has_to_be_here(string modules)
    {
        Assert.Equal(Ours, await AskAsync(modules, (OwnCall.Header, WordFor(Ours))));
        Assert.Null(await AskAsync(modules, (OwnCall.Header, WordFor(Another))));
    }

    /// <summary>Only a container of ours asks a part's own, so one that says no home is refused, but for the version before's while a deploy has both.</summary>
    [Fact]
    public async Task A_parts_own_container_refuses_what_says_no_home()
    {
        Assert.Null(await AskAsync("alpha"));
        Assert.Null(await AskAsync("alpha", (OwnCall.Header, "yes")));
        Assert.Null(await AskAsync("alpha", (Pipeline.BuildHeader, Here.Value)));
        Assert.Null(await AskAsync("alpha", (Pipeline.BuildHeader, "not a build")));
        Assert.Equal(Ours, await AskAsync("alpha", (Pipeline.BuildHeader, "ba9876543210")));
        Assert.Null(await AskAsync("alpha", (Pipeline.BuildHeader, "ba9876543210"), (OwnCall.Header, WordFor(Another))));
    }
}
