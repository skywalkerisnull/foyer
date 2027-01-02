using System.Collections.Concurrent;
using System.Security.Claims;
using Feeding.Module;
using Feeding.Module.Api;
using Feeding.Services;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Foyer.UnitTests;

/// <summary>A live page hears of its own home's changes and of no other's, for as long as the session it was opened with lasts (ADR-0028, step 7). Here a request says its home and session itself, in place of a sign-in.</summary>
public sealed class LivePagesTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private readonly Signal others = new();
    private WebApplication app = null!;

    /// <summary>What another container says.</summary>
    private sealed class Signal : IChangeSignal
    {
        public int Sent { get; private set; }
        public event Func<Guid?, Task>? Received;
        public Task SendAsync() { Sent++; return Task.CompletedTask; }
        public Task SayAsync(Guid? home) => Received!(home);
    }

    /// <summary>One with groups of a part's own, as cook mode has.</summary>
    private sealed class Rooms : Hub
    {
        public Task<Guid> Enter() => Task.FromResult(CurrentHome.Id);
        public Task Join() => Groups.AddToGroupAsync(Context.ConnectionId, LiveGroups.Mine("kitchen"));
    }

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Services.AddSingleton(new HomeMemory(1 << 20));
        builder.Services.AddSingleton<LivePages>().AddSingleton<ILivePages>(sp => sp.GetRequiredService<LivePages>()).Configure<HubOptions>(o => o.AddFilter<LivePages>());
        builder.Services.AddSingleton<IChangeSignal>(others).AddSingleton<IRealTimeService, ModuleChanges>().AddSingleton<Live, Counted>().AddSingleton<LiveChanges>();
        builder.Services.AddAuthorization(o => o.AddPolicy(Policies.Member, p => p.RequireAssertion(_ => true)));
        builder.Services.AddSignalR();
        app = builder.Build();
        app.Use(async (context, next) =>
        {
            var said = context.Request.Headers;
            context.User = new(new ClaimsIdentity([new("sub", said["Sub"].ToString())], "test"));
            context.Items["foyer.kept"] = Guid.Parse(said["Session"]!);
            using var _ = CurrentHome.Be(Guid.Parse(said["Home"]!));
            await next(context);
        });
        app.UseAuthorization();
        app.MapHub<FeedingHub>("/live");
        app.MapHub<Rooms>("/rooms");
        app.Services.GetRequiredService<LiveChanges>();
        await app.StartAsync(Ct);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private async Task<(HubConnection Hub, BlockingCollection<string> Heard, Guid Session)> OpenAsync(Guid home, string at = "/live", string sub = "alex", HttpTransportType way = HttpTransportType.WebSockets)
    {
        var session = Guid.NewGuid();
        var hub = new HubConnectionBuilder().WithUrl(app.Urls.Single() + at, way, o =>
        {
            (o.Headers["Home"], o.Headers["Sub"], o.Headers["Session"]) = (home.ToString(), sub, session.ToString());
        }).Build();
        var heard = new BlockingCollection<string>();
        hub.On<string>("changed", heard.Add);
        await hub.StartAsync(Ct);
        return (hub, heard, session);
    }

    private static string Next(BlockingCollection<string> heard) => heard.TryTake(out var said, TimeSpan.FromSeconds(10)) ? said : throw new TimeoutException("It heard nothing.");
    private static void Nothing(BlockingCollection<string> heard) => Assert.False(heard.TryTake(out var said, 300), $"It heard {said}.");

    private async Task ChangeAsync(Guid home)
    {
        using var _ = CurrentHome.Be(home);
        await app.Services.GetRequiredService<IRealTimeService>().NotifyDataChanged();
    }

    private string VersionOf(Guid home)
    {
        using var _ = CurrentHome.Be(home);
        return app.Services.GetRequiredService<Live>().VersionAsync(Ct).Result;
    }

    /// <summary>As the database counts them, a home at a time.</summary>
    internal sealed class Counted() : Live(null!, TimeProvider.System)
    {
        private readonly ConcurrentDictionary<Guid, int> homes = new();
        public override Task<string> VersionAsync(CancellationToken ct) => Task.FromResult($"{homes.GetValueOrDefault(CurrentHome.Id)}");
        internal override Task NextAsync() => Task.FromResult(homes.AddOrUpdate(CurrentHome.Id, 1, (_, n) => n + 1));
    }

    [Theory, InlineData(HttpTransportType.WebSockets), InlineData(HttpTransportType.LongPolling), InlineData(HttpTransportType.ServerSentEvents)]
    public async Task A_page_hears_of_its_own_homes_changes_only(HttpTransportType way)
    {
        var (a, atA, _) = await OpenAsync(A, way: way);
        await using var __ = a;
        var (b, atB, _) = await OpenAsync(B, way: way);
        await using var ___ = b;
        // As it connects, what it should be showing.
        var (firstA, firstB) = (Next(atA), Next(atB));
        Assert.Equal((VersionOf(A), VersionOf(B)), (firstA, firstB));

        await ChangeAsync(A);
        var then = Next(atA);
        Assert.NotEqual(firstA, then);
        Assert.Equal(then, VersionOf(A));
        Nothing(atB);
        // And so its page isn't behind either.
        Assert.Equal(firstB, VersionOf(B));
        Assert.Equal(1, others.Sent);

        await others.SayAsync(B);
        Assert.Equal(VersionOf(B), Next(atB));
        Nothing(atA);
    }

    [Fact]
    public async Task What_may_be_any_homes_is_told_to_all()
    {
        var (a, atA, _) = await OpenAsync(A);
        await using var __ = a;
        var (b, atB, _) = await OpenAsync(B);
        await using var ___ = b;
        var (firstA, firstB) = (Next(atA), Next(atB));
        await others.SayAsync(null);
        var (thenA, thenB) = (Next(atA), Next(atB));
        Assert.True(long.Parse(thenA, null) > long.Parse(firstA, null) && long.Parse(thenB, null) > long.Parse(firstB, null));
    }

    /// <summary>Open in one home, and its browser goes on to another in another tab: nothing of the first reaches that browser after that.</summary>
    [Theory, InlineData(HttpTransportType.WebSockets), InlineData(HttpTransportType.LongPolling), InlineData(HttpTransportType.ServerSentEvents)]
    public async Task Once_its_session_has_ended_a_page_hears_nothing_more(HttpTransportType way)
    {
        var (page, heard, session) = await OpenAsync(A, way: way);
        await using var _ = page;
        var (other, atOther, _) = await OpenAsync(A, way: way);
        await using var __ = other;
        Next(heard);
        Next(atOther);
        var closed = new TaskCompletionSource();
        page.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        var pages = app.Services.GetRequiredService<LivePages>();
        Assert.Equal(2, pages.Open.Count);
        Assert.Contains(new LivePage(A, "alex", session), pages.Open);
        pages.Close(p => p.Session == session);
        await ChangeAsync(A);
        Next(atOther);
        Nothing(heard);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        // It connects again with the sign-in its browser has by then.
        var (again, atAgain, _) = await OpenAsync(B, way: way);
        await using var ___ = again;
        Next(atAgain);
        await ChangeAsync(A);
        Nothing(atAgain);
    }

    [Fact]
    public async Task A_parts_own_groups_are_a_homes_too()
    {
        var (a, atA, _) = await OpenAsync(A, "/rooms");
        await using var __ = a;
        var (b, atB, _) = await OpenAsync(B, "/rooms");
        await using var ___ = b;
        Assert.Equal((A, B), (await a.InvokeAsync<Guid>("Enter", Ct), await b.InvokeAsync<Guid>("Enter", Ct)));
        await a.InvokeAsync("Join", Ct);
        await b.InvokeAsync("Join", Ct);
        using var _ = CurrentHome.Be(B);
        await app.Services.GetRequiredService<IHubContext<Rooms>>().Clients.Group(LiveGroups.Mine("kitchen")).SendAsync("changed", "dinner", Ct);
        Assert.Equal("dinner", Next(atB));
        Nothing(atA);
    }
}
