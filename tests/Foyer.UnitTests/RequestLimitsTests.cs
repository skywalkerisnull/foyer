using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foyer.UnitTests;

/// <summary>Who is counted, by what, and who never is (ADR-0019, step 7).</summary>
public sealed class RequestLimitsTests : IDisposable
{
    private const string Home = "203.0.113.7";
    private static readonly EphemeralDataProtectionProvider Keys = new();
    private readonly SettingsReader settings;
    private readonly RequestLimits limits;

    private sealed class Watched : IModule
    {
        public ModuleInfo Info { get; } = new("watched", "Watched", "", "list", "#fff", [new("/watched/one", "One", "list")], [], Ongoing: ["/watched/picture"]);
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }
        public void Map(IEndpointRouteBuilder routes) { }
    }

    private sealed class SignInAt : IOptionsMonitor<OpenIdConnectOptions>
    {
        public OpenIdConnectOptions CurrentValue { get; } = new() { CallbackPath = "/signin-oidc" };
        public OpenIdConnectOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<OpenIdConnectOptions, string?> listener) => null;
    }

    public RequestLimitsTests()
    {
        var modules = new ModuleSet([new Alpha(), new Watched()], new ConfigurationBuilder().Build());
        limits = Limits(modules, out settings);
    }

    private static RequestLimits Limits(ModuleSet modules, out SettingsReader settings, bool givesBack = false) =>
        new(settings = new(modules), modules, new(Keys, TimeProvider.System), new ModelProof(Keys, new UsedHere(), TimeProvider.System), new SignInAt(), TimeProvider.System, NullLogger<RequestLimits>.Instance, givesBack);

    /// <summary>With what's chosen, for the limits of a whole home (<see cref="HomeLimitsTests"/>).</summary>
    internal static RequestLimits With(ISettings chosen) => new(chosen, new ModuleSet([new Alpha(), new Watched()], new ConfigurationBuilder().Build()), new(Keys, TimeProvider.System), new ModelProof(Keys, new UsedHere(), TimeProvider.System), new SignInAt(), TimeProvider.System, NullLogger<RequestLimits>.Instance, false);

    public void Dispose() => limits.Dispose();

    private static ClaimsPrincipal Someone(string subject, string role = Roles.Adult, string? assistant = null)
    {
        List<Claim> claims = [new("sub", subject), new(Roles.ClaimType, role)];
        if (assistant is not null) claims.Add(new(Roles.AssistantClaim, assistant));
        return new(new ClaimsIdentity(claims, "test"));
    }

    private static DefaultHttpContext Asked(string path, ClaimsPrincipal? who = null, string from = Home)
    {
        var context = new DefaultHttpContext { User = who ?? new() };
        (context.Request.Path, context.Connection.RemoteIpAddress) = (path, IPAddress.Parse(from));
        return context;
    }

    private int Through(Func<HttpContext> asked, int tries) => Enumerable.Range(0, tries).Count(_ => limits.Now(asked()) is not { } counted || limits.Take(counted) is null);

    [Fact]
    public void Each_person_is_counted_alone_and_the_home_never_together()
    {
        // One stops at about their own; the others at the same address, a child and whoever is only signing in, don't notice.
        Assert.Equal(3000, Through(() => Asked("/alpha/plan", Someone("alex")), 5000));
        Assert.Equal(2000, Through(() => Asked("/alpha/plan", Someone("robin", Roles.Child)), 2000));
        Assert.Equal(200, Through(() => Asked("/alpha/plan"), 200));
        // Nor does going elsewhere give anyone more.
        Assert.Equal(0, Through(() => Asked("/alpha/plan", Someone("alex"), "198.51.100.1"), 1000));
    }

    [Fact]
    public void An_assistant_never_uses_up_its_persons()
    {
        Assert.Equal(600, Through(() => Asked("/mcp", Someone("alex", assistant: "helper")), 2000));
        Assert.Equal(100, Through(() => Asked("/mcp", Someone("alex", assistant: "other")), 100));
        Assert.Equal(1000, Through(() => Asked("/alpha/plan", Someone("alex")), 1000));
    }

    [Fact]
    public void Signed_out_is_by_address_and_the_least()
    {
        Assert.Equal(300, Through(() => Asked("/"), 1000));
        Assert.Equal(100, Through(() => Asked("/", from: "198.51.100.1"), 100));
        // Signed in without a place here is no better than signed out.
        Assert.Equal(RequestLimits.SignedOut, limits.Now(Asked("/", new(new ClaimsIdentity([new("sub", "who")], "test"))))!.Value.By);
        Assert.True(RequestLimits.SignIn.Read(RequestLimits.SignIn.Usual) is not null && settings.Get(RequestLimits.SignIn) < settings.Get(RequestLimits.SignedOut) && settings.Get(RequestLimits.SignedOut) < settings.Get(RequestLimits.Person));
    }

    [Fact]
    public void Coming_back_from_signing_in_has_a_count_of_its_own()
    {
        var counted = limits.BeforeSignIn(Asked("/signin-oidc"))!.Value;
        Assert.Equal((RequestLimits.SignIn, 30), (counted.By, counted.Most));
        Assert.Null(limits.BeforeSignIn(Asked("/alpha/plan")));
        // Though the address has nothing left for the rest, signing in still goes.
        Through(() => Asked("/"), 1000);
        Assert.Null(limits.Take(counted));
        // With the one above, 30.
        Assert.Equal(29, Enumerable.Range(0, 100).Count(_ => limits.Take(counted) is null));
        // How long until there's another.
        using var usual = Limits(new ModuleSet([new Watched()], new ConfigurationBuilder().Build()), out _, givesBack: true);
        Assert.InRange(Enumerable.Range(0, 100).Select(_ => usual.Take(counted)).First(w => w is not null)!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData("/alpha/hubs/live")]
    [InlineData("/watched/picture/7/still")]
    [InlineData("/health/live")]
    public void What_keeps_a_page_going_is_counted_only_for_whoever_isnt_signed_in(string path)
    {
        Assert.Null(limits.Now(Asked(path, Someone("alex"))));
        Assert.Equal(RequestLimits.SignedOut, limits.Now(Asked(path))!.Value.By);
    }

    [Fact]
    public void Foyers_own_calls_arent_counted_and_nobody_else_can_say_they_are_one()
    {
        Assert.Null(limits.Now(Asked("/v1/parts", from: "127.0.0.1")));
        Assert.Null(limits.Now(Asked("/v1/parts", from: "::ffff:127.0.0.1")));
        // A part's files are passed on uncounted only where it runs elsewhere. Asked of one that's here, or of none, nothing's there.
        Assert.NotNull(limits.Now(Asked("/watched/_assets/none.js")));
        Assert.NotNull(limits.Now(Asked("/nobody/_assets/none.js")));
        using var split = Limits(new ModuleSet([new Watched()], new ConfigurationBuilder().AddInMemoryCollection([new("Remote:watched", "http://watched:8080")]).Build()), out _);
        Assert.Null(split.Now(Asked("/watched/_assets/one.js")));
        HttpContext With(string header, string word)
        {
            var context = Asked("/v1/parts", from: "172.18.0.5");
            context.Request.Headers[header] = word;
            return context;
        }

        // In the middle: the last letter can stand for bits that aren't read.
        static string Flipped(string word) => word[..(word.Length / 2)] + (word[word.Length / 2] == 'A' ? 'B' : 'A') + word[(word.Length / 2 + 1)..];
        using var home = CurrentHome.Be(Guid.NewGuid());
        var own = new OwnCall(Keys, TimeProvider.System).Word();
        Assert.Null(limits.Now(With(OwnCall.Header, own)));
        Assert.Null(limits.Now(With(ModelProof.Header, new ModelProof(Keys, new UsedHere(), TimeProvider.System).Make("/a", []))));
        foreach (var forged in new[] { "", "yes", Flipped(own), new OwnCall(new EphemeralDataProtectionProvider(), TimeProvider.System).Word(), Keys.CreateProtector("foyer.model-question.v1").Protect("1"), new('x', 5000) }) Assert.NotNull(limits.Now(With(OwnCall.Header, forged)));
    }

    [Fact]
    public void An_old_word_isnt_one()
    {
        var clock = new Clock();
        var (makes, reads) = (new OwnCall(Keys, clock), new OwnCall(Keys, clock));
        var home = Guid.NewGuid();
        using var _ = CurrentHome.Be(home);
        var word = makes.Word();
        Assert.Equal(home, reads.Home(word));
        clock.Now += TimeSpan.FromMinutes(4);
        Assert.Equal(word, makes.Word());
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.NotEqual(word, makes.Word());
        Assert.Equal(home, reads.Home(word));
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.Null(reads.Home(word));
        Assert.Equal(home, reads.Home(makes.Word()));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_home_is_one_address_of_either_kind()
    {
        Assert.Equal(RequestLimits.Address(IPAddress.Parse("2001:db8:1:2::1")), RequestLimits.Address(IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.NotEqual(RequestLimits.Address(IPAddress.Parse("2001:db8:1:2::1")), RequestLimits.Address(IPAddress.Parse("2001:db8:1:3::1")));
        Assert.Equal(RequestLimits.Address(IPAddress.Parse(Home)), RequestLimits.Address(IPAddress.Parse("::ffff:" + Home)));
    }

    /// <summary>Used up, then made another by whoever runs Foyer: the new one holds from the next request.</summary>
    [Fact]
    [Setting("home.rate_requests")]
    [Setting("home.rate_assistants")]
    [Setting("home.rate_signed_out")]
    [Setting("home.rate_sign_in")]
    public void Each_limit_is_whoever_runs_foyers_and_in_use_at_once()
    {
        foreach (var limit in RequestLimits.All)
        {
            Assert.Equal((SettingLevel.Platform, SettingLevel.Platform, Takes.Live), (limit.Highest, limit.Lowest, limit.Takes));
            // Too low could shut people out, so it's tried first.
            Assert.True(limit.Risky);
            HttpContext One() => Asked(limit == RequestLimits.SignIn ? "/signin-oidc" : "/alpha/plan", limit == RequestLimits.Person ? Someone("alex") : limit == RequestLimits.Assistant ? Someone("alex", assistant: "helper") : null);
            int Go(int tries) => Enumerable.Range(0, tries).Count(_ => limits.Take((limits.BeforeSignIn(One()) ?? limits.Now(One()))!.Value) is null);
            Go(settings.Get((Setting<int>)limit) * 2);
            Assert.Equal(0, Go(10));
            settings.TakeUp(new([new(limit.Id, From.Platform, null, "", new(limit.Least.ToString(System.Globalization.CultureInfo.InvariantCulture)))], new Dictionary<string, Guid>(), new(1, default)));
            Assert.Equal(limit.Least, Go(limit.Least * 2));
        }
    }

    private static HttpContext Asked(string path, string what, string how, string cookie = "", string accept = "")
    {
        var context = Asked(path);
        foreach (var (name, value) in new[] { ("Sec-Fetch-Dest", what), ("Sec-Fetch-Mode", how), ("Cookie", cookie), ("Accept", accept) }) if (value.Length > 0) context.Request.Headers[name] = value;
        context.Request.Method = "GET";
        return context;
    }

    /// <summary>Another site's page can have a browser here ask for anything, but only as a picture, a script, a frame or the like.</summary>
    [Theory]
    [InlineData("document", "navigate", "", true)]
    [InlineData("empty", "navigate", "", true)] // passed on by js/sw.js
    [InlineData("empty", "same-origin", "", true)] // the same, as another browser may say it
    [InlineData("empty", "", "", true)]
    [InlineData("empty", "no-cors", "", false)]
    [InlineData("", "", "text/html,*/*;q=0.8", true)]
    [InlineData("image", "no-cors", "", false)]
    [InlineData("iframe", "navigate", "", false)]
    [InlineData("empty", "cors", "text/html", false)]
    [InlineData("", "", "image/avif,*/*;q=0.8", false)]
    public void Only_a_page_gets_the_way_in_when_the_address_has_none_left(string what, string how, string accept, bool page)
    {
        const string Begun = ".AspNetCore.Correlation.abc=N";
        Assert.Equal(page, RequestLimits.MaySignIn(Asked("/alpha/plan", what, how, accept: accept)));
        Assert.Equal(!page, limits.IsNoWayBack(Asked("/signin-oidc", what, how, Begun, accept)));
        // From no sign-in begun here it's no way back however it's asked for, and nowhere else is one.
        Assert.True(limits.IsNoWayBack(Asked("/signin-oidc", what, how, "other=1", accept)));
        Assert.False(limits.IsNoWayBack(Asked("/alpha/plan", what, how, "", accept)));
    }

    [Fact]
    public void The_way_in_is_for_whoever_is_signed_out_and_for_pages()
    {
        HttpContext Page(string path) => Asked(path, "document", "navigate");
        foreach (var path in new[] { "/v1/parts", "/alpha/hubs/live", "/health/ready" }) Assert.False(RequestLimits.MaySignIn(Page(path)));
        var (post, nobody) = (Page("/"), Page("/"));
        post.Request.Method = "POST";
        nobody.User = new(new ClaimsIdentity([new("sub", "who")], "test"));
        Assert.False(RequestLimits.MaySignIn(post));
        Assert.False(RequestLimits.MaySignIn(nobody));
        // Who has no place here can't use up what signing in needs.
        Assert.NotEqual(limits.Now(nobody)!.Value.Whose, limits.Now(Page("/"))!.Value.Whose);
    }

    /// <summary>What waits on a phone is sent again, and never dropped as refused.</summary>
    [Fact]
    public void Too_much_at_once_isnt_a_no_to_what_waits()
    {
        var modules = new ModuleSet([new Alpha()], new ConfigurationBuilder().Build());
        var offline = new Assets(modules).Read("js/offline.js");
        var live = offline[offline.IndexOf("async function live", StringComparison.Ordinal)..offline.IndexOf("const couldnt", StringComparison.Ordinal)];
        Assert.Matches(new Regex(@"status === 429\) throw"), live);
        // The same for one that's still being done.
        Assert.Contains($"response.headers.has('{SentChanges.NotYet}') ||", live);
        // And one sent with a tap is kept too, but only when it's what was turned away: the page after it says "GET", and by then it's done.
        Assert.Contains("xhr?.status === 429 && xhr.getResponseHeader('" + RequestLimitsPipeline.Refused + "') === 'POST'", offline);
        Assert.Contains("getResponseHeader('" + RequestLimitsPipeline.Refused + "') === 'GET'", new Assets(modules).Read("js/foyer.js"));
        Assert.Matches(new Regex(@"status === 429\) throw"), new Assets(modules).Read("js/sw.js"));
    }
}
