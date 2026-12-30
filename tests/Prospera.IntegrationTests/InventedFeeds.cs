using Foyer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prospera.Server.Data;
using Prospera.Server.Feeds;

namespace Prospera.IntegrationTests;

/// <summary>
/// Bank feeds for tests: invented companies in place of the real ones, which no test ever asks anything, and rounds that go when a test says so. The server's own job is there and always finds it is the
/// quiet part of the night.
/// </summary>
internal static class InventedFeeds
{
    public static void UseInventedFeeds(this IServiceCollection services, IReadOnlyList<IBankFeedProvider> providers)
    {
        services.RemoveAll<IBankFeedProvider>();
        foreach (var provider in providers) services.AddSingleton(provider);
        services.AddSingleton(s => ActivatorUtilities.CreateInstance<FeedRounds>(s, (TimeProvider)new Night()));
    }

    /// <summary>Times everything about feeds by a test's clock.</summary>
    public static void UseFeedClock(this IServiceCollection services, TimeProvider clock)
    {
        services.AddScoped(s => ActivatorUtilities.CreateInstance<BankFeedGrpcService>(s, clock));
        services.AddScoped(s => ActivatorUtilities.CreateInstance<Server.Imports.ImportGrpcService>(s, clock));
        services.AddScoped(s => ActivatorUtilities.CreateInstance<PendingPayments>(s, clock));
    }

    /// <summary>One round now: whatever is due.</summary>
    /// <returns>How many connections were asked.</returns>
    public static Task<int> FetchDueAsync(this IServiceProvider services, CancellationToken ct) =>
        FeedWorker.RoundAsync(services.GetRequiredService<IServiceScopeFactory>(), ActivatorUtilities.CreateInstance<FeedRounds>(services, (TimeProvider)new Daytime()), ct);

    /// <summary>The next day's round: it is every connection's turn, and nothing was read in the last six hours.</summary>
    public static async Task<int> FetchAgainAsync(this IServiceProvider services, CancellationToken ct)
    {
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProsperaDbContext>();
            await db.FeedAccounts.ExecuteUpdateAsync(set => set.SetProperty(a => a.FetchedAt, (DateTimeOffset?)null), ct);
            await db.FeedConnections.ExecuteUpdateAsync(set => set.SetProperty(c => c.ListedAt, (DateTimeOffset?)null), ct);
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.FeedTurns.ExecuteUpdateAsync(set => set.SetProperty(t => t.DueAt, now), ct);
        }

        return await services.FetchDueAsync(ct);
    }

    /// <summary>Three in the morning at home, which is Brisbane unless somebody says otherwise.</summary>
    private sealed class Night : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 7, 1, 17, 0, 0, TimeSpan.Zero);
    }

    /// <summary>The real time, but when that is in the quiet part of the night: then the morning after. Nobody waits for a turn.</summary>
    private sealed class Daytime : TimeProvider
    {
        private static readonly TimeZoneInfo Home = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

        public override DateTimeOffset GetUtcNow()
        {
            var now = DateTimeOffset.UtcNow;
            return FeedTimes.IsQuiet(now, Home) ? now.AddHours(3) : now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? TimeSpan.Zero : dueTime, period);
    }
}
