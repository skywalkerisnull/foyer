using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;
using Feeding.Module.Tests.Web;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>Every part shares one pool, and here it has eight connections and one that listens. Calls that each held one while they waited for another would stop here.</summary>
public class ManyAtOnceTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ten_connections_are_enough_for_a_whole_household_at_once()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg");
        var adult = await app.SignInAsync("sam");
        string[] pages = ["today", "timeline", "charts/growth", "foods", "solids", "solids/plan", "medicines", "sleep", "observations", $"foods/{egg.Id}"];
        var most = 0L;
        using var done = new CancellationTokenSource();
        var watching = WatchAsync();
        var asked = Enumerable.Range(0, 60).Select(async i =>
        {
            using var page = await adult.GetAsync("/feeding/" + pages[i % pages.Length], Ct);
            Assert.True(page.StatusCode == HttpStatusCode.OK, $"{pages[i % pages.Length]}: {(int)page.StatusCode}");
        });
        var logged = Enumerable.Range(0, 30).Select(i => api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 60 + i, ClientId = Rest.NewId() }));
        await Task.WhenAll([.. asked, .. logged]).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await done.CancelAsync();
        await watching;
        Assert.Equal(30, (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds.Count);
        Assert.InRange(most, 1, 10);

        async Task WatchAsync()
        {
            await using var data = NpgsqlDataSource.Create(app.Database);
            while (!done.IsCancellationRequested)
            {
                await using var count = data.CreateCommand("SELECT count(*) FROM pg_stat_activity WHERE application_name = 'foyer' AND datname = current_database()");
                most = Math.Max(most, (long)(await count.ExecuteScalarAsync(Ct))!);
                await Task.Delay(20, Ct);
            }
        }
    }
}
