using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>Which child, in the top bar and on the forms, for one to five of them, from the narrowest phone to a desktop. Pictures where FEEDING_SHOTS says.</summary>
public class ChildColourJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static readonly string[] Names = ["Wren", "Jay", "Ash", "Persimmon-Marigold", "Sky"];

    private static async Task ChildrenAsync(HttpClient api, int how)
    {
        var first = await api.GetAsync<Baby>("baby?baby_id=1");
        first.Name = Names[0];
        await api.PutAsync<Baby>("baby?baby_id=1", first);
        foreach (var name in Names[1..how]) await api.PostAsync<Baby>("babies", new Baby { Name = name, ClientId = Rest.NewId() });
    }

    [Theory]
    [InlineData(1, 320, false), InlineData(1, 1280, true), InlineData(2, 390, false), InlineData(2, 820, true), InlineData(2, 1280, false)]
    [InlineData(3, 320, true), InlineData(3, 1280, false), InlineData(5, 320, false), InlineData(5, 390, true), InlineData(5, 1280, true)]
    public async Task The_top_bar_says_whose_it_is_and_keeps_its_tools_on_the_screen(int children, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await ChildrenAsync(api, children);
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        var look = $"{children}-{width}-{(dark ? "dark" : "light")}";
        await page.GotoAsync(app.Address + "feeding/today?baby=1");
        await Expect(page.Locator("header .kid-who")).ToContainTextAsync("Wren");
        foreach (var tool in (string[])["Ask Lumen", "Search", "Needs a look"])
        {
            var link = page.Locator($"header .tools [aria-label='{tool}']");
            if (await link.CountAsync() == 0) continue;
            var at = (await link.BoundingBoxAsync())!;
            Assert.True(at.X >= 0 && at.X + at.Width <= width, $"{tool} is off the screen");
        }

        await visit.LooksRightAsync("today-" + look);
        if (children > 1)
        {
            // Tabs where there's room, or else the list.
            var tabs = page.Locator("header .kid-tabs");
            if (!await tabs.IsVisibleAsync()) await page.Locator("header summary.kid-now").ClickAsync();
            await visit.LooksRightAsync("choose-" + look);
            await page.Locator("header .kid-go:visible a", new() { HasText = "Jay" }).ClickAsync();
            await Expect(page.Locator("header .kid-who")).ToHaveAttributeAsync("data-colour", "pink");
        }

        await page.GotoAsync(app.Address + "feeding/log/feed?baby=1");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Log a feed for Wren");
        await visit.LooksRightAsync("feed-" + look);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_form_left_open_in_one_tab_saves_for_the_child_it_says(bool script)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await ChildrenAsync(api, 2);
        await using var visit = await Visit.StartAsync(Browsers, app, script, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/log/feed?baby=1");
        var other = await page.Context.NewPageAsync();
        await other.GotoAsync(app.Address + "feeding/today?baby=2");
        await Expect(page.Locator("header .kid-who")).ToContainTextAsync("Wren");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save for Wren", Exact = true }).ClickAsync();
        await Expect(page.Locator("header .kid-who")).ToContainTextAsync("Wren");
        Assert.Single((await api.GetAsync<ListFeedsResponse>("feeds?baby_id=1")).Feeds);
    }
}
