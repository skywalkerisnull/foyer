using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using Foyer.Host.Parts;
using Foyer.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.IntegrationTests;

/// <summary>What Foyer asks of the database with nobody there: what a home costs that's asleep (docs/adr/0030).</summary>
public sealed class AtRestTests(Services services)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    /// <summary>In two minutes: some 180, and more for the jobs of the parts that only come round every few minutes. It was 393 when settings were asked every 2 seconds and each part said every 5 that it runs. Brought down with each
    /// thing that's made quieter, and never up without saying why.</summary>
    private const int Most = 230;

    [Fact]
    public async Task With_nobody_there_the_database_is_left_alone()
    {
        // Ten times as fast, so two minutes are twelve seconds.
        await using var foyer = await Arrangement.StartAsync(services, split: false, ["mise", "potager", "tablinum", "prospera", "feeding"],
            () => [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Tablinum.TablinumModule(), new Prospera.Server.ProsperaModule(), new Feeding.Module.FeedingModule()], s => s.AddSingleton<TimeProvider>(new Fast(10)));
        // Somebody to be told of things, who then goes away.
        using var alex = await foyer.SignInAsync("alex");
        (await alex.GetAsync("/", Ct)).EnsureSuccessStatusCode();
        // A minute after the last of it, however long that took. What looks often then ends the wait it was in.
        var presence = foyer.Front.Services.GetRequiredService<Foyer.Host.Parts.Presence>();
        for (var i = 0; i < 300 && !presence.IsAway; i++) await Task.Delay(100, Ct);
        Assert.True(presence.IsAway);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        string[] asked;
        using (var listening = new Asked(foyer.Database))
        {
            await Task.Delay(TimeSpan.FromSeconds(12), Ct);
            asked = [.. listening.All];
        }

        var most = asked.GroupBy(s => s[..Math.Min(s.Length, 200)]).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key.ReplaceLineEndings(" ")}");
        Assert.True(asked.Length is > 0 and <= Most, $"{asked.Length} statements in two minutes with nobody there, and {Most} is the most:\n{string.Join('\n', most.Take(60))}");
    }

    /// <summary>What was changed while a part's container had nobody is in the first page it draws, and not only in the next.</summary>
    [Fact]
    public async Task Whoever_comes_back_has_what_was_changed_meanwhile()
    {
        await using var foyer = await Arrangement.StartAsync(services, split: true, null, null, s => s.AddSingleton<TimeProvider>(new Fast(10)), "--Home:UnusedLook=00:01:00");
        using var parent = await foyer.ApiAsync("parent");
        using var alex = await foyer.SignInAsync("alex");
        Assert.DoesNotContain("data-clock", await alex.GetStringAsync("/alpha/plan", Ct), StringComparison.Ordinal);
        for (var away = foyer.Of("alpha").Services.GetRequiredService<Presence>(); !away.IsAway;) await Task.Delay(50, Ct);
        (await parent.PutAsJsonAsync("/v1/settings/home.clock", new { value = "24" }, Ct)).EnsureSuccessStatusCode();
        Assert.Contains("data-clock=\"24\"", await alex.GetStringAsync("/alpha/plan", Ct), StringComparison.Ordinal);
    }

    /// <summary>A clock that's faster than it should be.</summary>
    internal sealed class Fast(int times) : TimeProvider
    {
        private readonly DateTimeOffset from = System.GetUtcNow();
        private readonly long began = System.GetTimestamp();
        public override long GetTimestamp() => began + (System.GetTimestamp() - began) * times;
        public override DateTimeOffset GetUtcNow() => from + GetElapsedTime(began, GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new Timer(System.CreateTimer(callback, state, Sooner(dueTime), Sooner(period)), this);
        private TimeSpan Sooner(TimeSpan t) => t <= TimeSpan.Zero ? t : TimeSpan.FromMilliseconds(Math.Max(1, t.TotalMilliseconds / times));

        private sealed class Timer(ITimer its, Fast clock) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => its.Change(clock.Sooner(dueTime), clock.Sooner(period));
            public void Dispose() => its.Dispose();
            public ValueTask DisposeAsync() => its.DisposeAsync();
        }
    }
}

/// <summary>What's asked of one database by this process, from when it's made.</summary>
internal sealed class Asked : IDisposable
{
    private readonly ActivityListener heard;
    public ConcurrentQueue<string> All { get; } = new();

    public Asked(string database)
    {
        var name = new Npgsql.NpgsqlConnectionStringBuilder(database).Database;
        heard = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Npgsql", Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => { if (Equals(a.GetTagItem("db.namespace") ?? a.GetTagItem("db.name"), name) && (a.GetTagItem("db.query.text") ?? a.GetTagItem("db.statement")) is string text) All.Enqueue(text); },
        };
        ActivitySource.AddActivityListener(heard);
    }

    public void Dispose() => heard.Dispose();
}
