using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>What's kept, in figures.</summary>
public class KeptTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<FeedingContext> ContextAsync(FeedingApp app) => app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);

    [Fact]
    public async Task How_much_is_kept_and_deleted_and_when_it_last_changed()
    {
        await using var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        using var api = await app.ApiAsync();
        var browser = await app.SignInAsync("sam");
        Assert.Null((await api.GetAsync<GetRecordsKeptResponse>("files/kept")).LastWriteTime);
        Assert.Contains("Nothing is recorded yet", Browsing.Words(await browser.PageAsync("/feeding/files")));

        await api.PostAsync<Nappy>("nappies", new Nappy { Time = Rest.Ago(2), Wet = NappySize.Large });
        var feed = await api.PostAsync<Feed>("feeds", new Feed { Time = Rest.Ago(1), Ebm = true, EbmMl = 120 });
        await api.PostAsync<Measurement>("measurements", new Measurement { Time = Rest.Ago(3), WeightKg = 7.85 });
        await api.FoodAsync("Oats");
        Assert.Equal(HttpStatusCode.OK, await api.StatusAsync(HttpMethod.Delete, $"feeds/{feed.Id}"));
        // Deleting is the last there was.
        var at = new DateTime(2026, 12, 20, 14, 30, 0, DateTimeKind.Utc);
        await using (var db = await ContextAsync(app))
        {
            await db.Database.ExecuteSqlAsync($"UPDATE \"FeedingEntries\" SET \"CreatedAt\" = {at.AddDays(-9)}, \"UpdatedAt\" = NULL, \"DeletedAt\" = CASE WHEN \"IsDeleted\" THEN {at} END", Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE \"Measurements\" SET \"CreatedAt\" = {at.AddDays(-9)}, \"UpdatedAt\" = {at.AddDays(-1)}", Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE \"SolidFoods\" SET \"CreatedAt\" = {at.AddDays(-9)}, \"UpdatedAt\" = NULL", Ct);
        }

        var kept = await api.GetAsync<GetRecordsKeptResponse>("files/kept");
        Assert.Equal([("Feeds and nappies", 1, 1), ("Measurements", 1, 0), ("Foods", 1, 0)], kept.Kinds.Where(k => k.Kept + k.Deleted > 0).Select(k => (k.Name, k.Kept, k.Deleted)));
        Assert.Equal(at, kept.LastWriteTime.ToDateTime());
        // Its own rows, and not the tables, which are as large as every home's together.
        Assert.InRange(kept.SizeBytes, 300, 20_000);
        var page = Browsing.Words(await browser.PageAsync("/feeding/files"));
        Assert.Contains("3 kept, 1 deleted", page);
        Assert.Contains("Last changed 21/12/2026 01:30", page);
        Assert.Matches(@"[\d.]+ (kB|MB) in the database", page);
        Assert.Matches(@"Feeds and nappies\s+1 deleted\s+1 kept", page);
    }
}
