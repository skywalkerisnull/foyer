using Feeding.Data;
using Feeding.Models;
using Feeding.Module.Api;
using Feeding.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests;

/// <summary>A turn has one connection for all of its work, so that a few at once don't wait for connections they have themselves.</summary>
public sealed class TurnsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppSetting Row(string key) => new() { Key = key, Value = "1" };

    [Fact]
    public async Task Two_turns_need_two_connections_and_no_more()
    {
        var database = await containers.NewDatabaseAsync();
        await using var app = await FeedingApp.StartAsync(containers, database, $"--ConnectionStrings:foyer={Foyer.Tests.TheApp.On(database)};Maximum Pool Size=2;Timeout=5");
        var (turns, contexts) = (app.Services.GetRequiredService<Turns>(), app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>());
        using var both = new Barrier(2);
        await Task.WhenAll(new[] { "one", "two" }.Select(what => Task.Run(() => turns.TakeAsync(what, async () =>
        {
            Assert.True(both.SignalAndWait(TimeSpan.FromSeconds(20), Ct));
            await using var db = await contexts.CreateDbContextAsync(Ct);
            db.AppSettings.Add(Row(what));
            return await db.SaveChangesAsync(Ct);
        }, Ct), Ct)));
        await using var after = await contexts.CreateDbContextAsync(Ct);
        Assert.Equal(2, await after.AppSettings.CountAsync(s => s.Key == "one" || s.Key == "two", Ct));
    }

    [Fact]
    public async Task All_of_it_is_kept_or_none_and_others_are_told_once_its_kept()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var (turns, contexts, changes) = (app.Services.GetRequiredService<Turns>(), app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>(), app.Services.GetRequiredService<IRealTimeService>());
        var found = new List<int>();
        changes.OnDataChanged += async _ =>
        {
            await using var db = await contexts.CreateDbContextAsync(Ct);
            found.Add(await db.AppSettings.CountAsync(s => s.Key.StartsWith("t."), Ct));
        };

        Task SaveAsync(string key) => SavedAsync(contexts, changes, key);
        await Assert.ThrowsAsync<InvalidTimeZoneException>(() => turns.TakeAsync<int>("one", async () =>
        {
            await SaveAsync("t.a");
            throw new InvalidTimeZoneException();
        }, Ct));
        Assert.Empty(found);

        await turns.TakeAsync("one", async () =>
        {
            await SaveAsync("t.a");
            // The same again is refused, and what was saved before it stands.
            await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync("t.a"));
            await SaveAsync("t.b");
            return true;
        }, Ct);
        Assert.Equal([2], found);
        await SaveAsync("t.c");
        Assert.Equal([2, 3], found);
    }

    private static async Task SavedAsync(IDbContextFactory<FeedingContext> contexts, IRealTimeService changes, string key)
    {
        await using var db = await contexts.CreateDbContextAsync(Ct);
        db.AppSettings.Add(Row(key));
        await db.SaveChangesAsync(Ct);
        await changes.NotifyDataChanged();
    }
}
