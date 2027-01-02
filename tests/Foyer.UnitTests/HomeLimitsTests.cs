using System.Net;
using System.Security.Claims;
using Foyer.Host.Connections;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Services;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foyer.UnitTests;

/// <summary>What one home may use of what every home shares, and what isn't offered where there are many (docs/design/homes-apart.md, step 12).</summary>
public sealed class HomeLimitsTests
{
    private static readonly Guid Maple = Guid.Parse("0199e000-0000-7000-8000-00000000000a"), Birch = Guid.Parse("0199e000-0000-7000-8000-00000000000b");

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Answers : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Asked);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static DefaultHttpContext By(string subject)
    {
        var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new("sub", subject), new(Roles.ClaimType, Roles.Adult)], "test")) };
        (context.Request.Path, context.Connection.RemoteIpAddress) = ("/people", IPAddress.Parse("203.0.113.7"));
        return context;
    }

    /// <summary>Alone, which is every Foyer there is: nothing is counted, and everything's offered.</summary>
    [Fact]
    public async Task A_home_that_runs_alone_has_none_of_them()
    {
        await using var app = OneWayOutTests.Whole();
        var (settings, configuration) = (app.Services.GetRequiredService<ISettings>(), app.Services.GetRequiredService<IConfiguration>());
        Assert.All(HomeLimits.All.Cast<Setting<int>>(), s => Assert.Equal((s.Id, 0, true), (s.Id, settings.Get(s), s.NoneIsOff)));
        Assert.All(ServiceKind.All, k => Assert.True(ManyHomes.Offers(configuration, k)));
        var limits = app.Services.GetRequiredService<RequestLimits>();
        using var home = CurrentHome.Be(Maple);
        var counted = limits.Now(By("alex"))!.Value;
        Assert.Null(limits.OfHome(counted));
        for (var i = 0; i < 2000; i++) Assert.True(limits.Enter(counted, out var done) && done is null);
    }

    [Fact]
    public async Task Where_there_are_many_each_is_on_and_the_files_still_win()
    {
        await using var app = OneWayOutTests.Whole(null, "--Foyer:HomesUnder=homes.example", "--Home:RateHome=77", "--Camera:Gateway=http://192.0.2.5:8889/nursery", "--Camera:Source=rtsp://192.0.2.6/", "--Ecowitt:Enabled=true", "--Ecowitt:BaseUrl=http://192.0.2.7", "--Ecowitt:NurseryChannel=2");
        var (settings, configuration) = (app.Services.GetRequiredService<ISettings>(), app.Services.GetRequiredService<IConfiguration>());
        Assert.Equal(77, settings.Get(RequestLimits.Home));
        Assert.All(HomeLimits.All.Cast<Setting<int>>(), s => Assert.NotEqual((s.Id, 0), (s.Id, settings.Get(s))));
        // One camera or station in the files would be every home's.
        Assert.Empty(configuration["Camera:Gateway"]!);
        Assert.Empty(configuration["Camera:Source"]!);
        Assert.False(configuration.GetValue<bool>("Ecowitt:Enabled"));
        Assert.Null(configuration.GetValue<int?>("Ecowitt:NurseryChannel"));
        Assert.Equal(["google", "gateway", "coles"], ServiceKind.All.Where(k => ManyHomes.Offers(configuration, k)).Select(k => k.Id));
    }

    /// <summary>What a home types as an address goes out to the internet or nowhere: what's on the network here is the installation's.</summary>
    [Theory, InlineData(HomeAssistantLink.Client), InlineData(Host.Calendar.WebCalendars.Client), InlineData("RecipeImporter"), InlineData("IPushTransport")]
    public async Task Where_there_are_many_nothing_a_home_gives_reaches_the_network_here(string client)
    {
        using var inside = new HttpListener();
        var port = Random.Shared.Next(20000, 60000);
        inside.Prefixes.Add($"http://127.0.0.1:{port}/");
        inside.Start();
        var came = inside.GetContextAsync();
        await using var app = OneWayOutTests.Whole(null, "--Foyer:HomesUnder=homes.example");
        using var home = CurrentHome.Be(Maple);
        using var http = app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(client);
        foreach (var to in new[] { $"http://127.0.0.1:{port}/", $"http://localhost:{port}/" }) await Assert.ThrowsAnyAsync<Exception>(() => http.GetAsync(new Uri(to), TestContext.Current.CancellationToken));
        Assert.False(came.IsCompleted);
    }

    [Fact, Setting("home.rate_home")]
    public void One_home_uses_up_its_own_requests_and_nobody_elses()
    {
        using var limits = Limits(new Chosen().With(RequestLimits.Home, 50));
        int Through(Guid of, int people, int tries)
        {
            using var home = CurrentHome.Be(of);
            return Enumerable.Range(0, tries).Count(n => limits.Now(By($"{of}-{n % people}")) is { } its && limits.Take(its) is null && limits.OfHome(its) is { } all && limits.Take(all) is null);
        }

        Assert.Equal(50, Through(Maple, 10, 200));
        Assert.Equal(50, Through(Birch, 10, 200));
        // A stranger at a home's address uses none of it.
        using var at = CurrentHome.Be(Maple);
        var stranger = new DefaultHttpContext();
        stranger.Request.Path = "/";
        Assert.Null(limits.OfHome(limits.Now(stranger)!.Value));
    }

    [Fact, Setting("home.requests_at_once")]
    public void Each_home_has_its_own_places_and_gets_them_back()
    {
        using var limits = Limits(new Chosen().With(RequestLimits.AtOnce, 3));
        var dones = new List<Action>();
        bool Enter(Guid of)
        {
            using var home = CurrentHome.Be(of);
            var ok = limits.Enter(limits.Now(By("alex"))!.Value, out var done);
            if (done is not null) dones.Add(done);
            return ok;
        }

        Assert.Equal([true, true, true, false, false], Enumerable.Range(0, 5).Select(_ => Enter(Maple)));
        Assert.True(Enter(Birch));
        dones[0]();
        Assert.Equal([true, false], [Enter(Maple), Enter(Maple)]);
        dones.ForEach(d => d());
    }

    [Fact, Setting("home.fetches_a_day")]
    public async Task What_a_home_has_fetched_is_counted_by_the_day_and_only_what_goes_out()
    {
        var clock = new Clock { Now = new(2026, 12, 20, 23, 0, 0, TimeSpan.Zero) };
        var (today, there) = (new FetchedToday(new Chosen().With(HomeLimits.FetchesADay, 2), clock, NullLogger<FetchedToday>.Instance), new Answers());
        using var http = new HttpClient(new CountsFetches(today, to => to.Host == "foyer.example") { InnerHandler = there });
        Task<HttpResponseMessage> AskAsync(string to = "https://weather.example/") => http.GetAsync(new Uri(to), TestContext.Current.CancellationToken);
        using (CurrentHome.Be(Maple))
        {
            await AskAsync();
            await AskAsync();
            // As if it were away, so whoever asked does what it does then.
            Assert.IsAssignableFrom<HttpRequestException>(await Assert.ThrowsAsync<FetchedEnoughException>(() => AskAsync()));
            await AskAsync("https://foyer.example/v1/parts");
        }

        using (CurrentHome.Be(Birch)) await AskAsync();
        using (CurrentHome.None()) await AskAsync();
        Assert.Equal(5, there.Asked);
        clock.Now += TimeSpan.FromHours(2);
        using (CurrentHome.Be(Maple)) await AskAsync();
        Assert.Equal(6, there.Asked);
    }

    private static RequestLimits Limits(ISettings settings) => RequestLimitsTests.With(settings);
}
