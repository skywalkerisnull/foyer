using Feeding.Data;
using Feeding.Module.Tests;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>A page that's open while the container it listens to goes, and another takes its place.</summary>
public class SeveralContainersJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    /// <summary>The one that went had saved a feed and told nobody, so the version is as it was. The page looks all the same, without being loaded again.</summary>
    [Fact]
    public async Task What_the_last_container_never_told_is_seen_with_the_next()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("html[data-feeding-live=on]")).ToBeAttachedAsync();
        var feed = page.Locator("#today, .fd").GetByRole(AriaRole.Link, new() { Name = "Formula", Exact = true });
        await Expect(feed).ToHaveCountAsync(0);
        await page.EvaluateAsync("() => { window.still = true; }");

        visit.Away = true;
        await app.GoAsync();
        await using (var db = Containers.Feeding(app.Database))
        {
            using var home = Foyer.CurrentHome.Be(Containers.Home);
            using var whose = WhoseRecords.Of(1);
            db.FeedingEntries.Add(new() { DateTime = DateTime.UtcNow.AddMinutes(-5), IsIF = true, ClientId = Guid.NewGuid() });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await app.ReturnAsync();
        await Expect(feed.First).ToBeVisibleAsync(new() { Timeout = 45_000 });
        Assert.True(await page.EvaluateAsync<bool>("() => window.still === true"));
        visit.Away = false;
    }
}
