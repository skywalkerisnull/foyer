using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class RoundJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    /// <summary>One tap from any page to any of the six, and the last feed there keeps up.</summary>
    [Theory, InlineData(true, 360, false), InlineData(true, 390, true), InlineData(true, 1100, false), InlineData(true, 1440, true), InlineData(false, 390, false)]
    public async Task Logging_is_one_tap_from_any_page(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(3) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/charts/sleep");
        var above = page.Locator(".above");
        foreach (var name in new[] { "Feed", "Nappy", "Sleep", "Solids", "Medicine", "Measure" })
        {
            var box = (await above.GetByRole(AriaRole.Link, new() { Name = name, Exact = true }).BoundingBoxAsync())!;
            Assert.True(box is { Width: >= 44, Height: >= 44 } && box.X >= 0 && box.X + box.Width <= width, $"{name} is {box.Width} by {box.Height} at {box.X}, of {width}.");
        }

        // As in today's app, a phone has only the buttons.
        var last = above.GetByText("Last feed");
        await (width < 800 ? Expect(last).ToBeHiddenAsync() : Expect(last).ToBeVisibleAsync());
        await visit.LooksRightAsync($"round-{width}{(script ? "" : "-plain")}");
        if (width >= 1440) await Expect(page.Locator(".beside").GetByRole(AriaRole.Link, new() { Name = "Growth" })).ToBeVisibleAsync();

        await above.GetByRole(AriaRole.Link, new() { Name = "Feed", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync(new() { Force = true });
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("120");
        await page.Locator("main").GetByRole(AriaRole.Button, new() { NameRegex = new("^Save") }).ClickAsync();
        if (!script)
        {
            await Expect(page.Locator("#today")).ToContainTextAsync("120 mL");
            return;
        }

        await Expect(page.Locator("dialog.fd-sheet")).ToBeHiddenAsync();
        await Expect(page).ToHaveURLAsync(app.Address + "feeding/charts/sleep");
        // The form took the minute it was opened in, which may be over.
        if (width >= 800) await Expect(above).ToContainTextAsync(new System.Text.RegularExpressions.Regex(@"Last feed\s+[01]m"));
    }

    /// <summary>Formula has nothing else to keep up, so the row over it sees to itself.</summary>
    [Fact]
    public async Task The_last_feed_keeps_up_over_a_page_with_nothing_else_to()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(3) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 1100, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/formula");
        await visit.ListeningAsync();
        var last = page.Locator("#live-round");
        await Expect(last).ToContainTextAsync("3h");
        // The other parent's.
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 100, Time = Rest.Ago(2) });
        await Expect(last).ToContainTextAsync("2h", new() { Timeout = 3_000 });
        // And one from the sheet over it, with what was typed there left as it was.
        await page.Locator("#age_months").FillAsync("5");
        await page.Locator(".above").GetByRole(AriaRole.Link, new() { Name = "Feed", Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync(new() { Force = true });
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("120");
        await page.Locator("#log").GetByRole(AriaRole.Button, new() { NameRegex = new("^Save") }).ClickAsync();
        await Expect(last).ToContainTextAsync("Last feed 0m ago", new() { Timeout = 3_000 });
        await Expect(page.Locator("#age_months")).ToHaveValueAsync("5");
        // On a phone it isn't shown, and nothing is asked for it. Wider again, it's as it is now.
        await page.SetViewportSizeAsync(390, 844);
        await Expect(last).ToBeHiddenAsync();
        var asked = 0;
        page.Request += (_, r) => asked += r.Url.EndsWith("/feeding/last-feed", StringComparison.Ordinal) ? 1 : 0;
        foreach (var feed in (await api.GetAsync<ListFeedsResponse>("feeds")).Feeds) (await api.DeleteAsync($"/feeding/v1/feeds/{feed.Id}", TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        Assert.Equal(0, asked);
        await page.SetViewportSizeAsync(1100, 844);
        await Expect(last).ToContainTextAsync("No feeds yet", new() { Timeout = 3_000 });
    }

    /// <summary>Opened by its address, so nothing before it said what the time is.</summary>
    [Fact]
    public async Task The_last_feed_is_right_on_a_device_whose_clock_isnt()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 90, Time = Rest.Ago(3) });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 1100, false, clock: DateTime.UtcNow.AddHours(2));
        await visit.Page.GotoAsync(app.Address + "feeding/formula");
        await visit.ListeningAsync();
        await Expect(visit.Page.Locator("#live-round")).ToContainTextAsync("Last feed 3h");
    }
}
