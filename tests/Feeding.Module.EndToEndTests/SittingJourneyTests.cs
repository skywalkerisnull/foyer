using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class SittingJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static ILocator Food(IPage page, string name) => page.GetByRole(AriaRole.Checkbox, new() { Name = name });

    [Theory, MemberData(nameof(Ways))]
    public async Task Whats_been_eaten_is_put_right_and_a_reaction_logged_from_it(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var foods = new List<int>();
        foreach (var name in (string[])["Pear", "Yoghurt", "Scrambled egg", "Sweet potato", "Banana"]) foods.Add((await api.FoodAsync(name)).Id);
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(26), TimeZone = "Australia/Brisbane", MealOfDay = MealOfDay.Lunch, FoodIds = { foods.Take(4) } });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/solids");
        await page.Locator("#live-week").ScrollIntoViewIfNeededAsync();
        await visit.LooksRightAsync(Named("solids-week", script, width));

        // It was banana, and not pear.
        await page.Locator("#live-week").GetByRole(AriaRole.Link, new() { Name = "Change Lunch" }).ClickAsync();
        await Expect(Food(page, "Pear")).ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("sitting", script, width));
        await Food(page, "Pear").UncheckAsync();
        await Food(page, "Banana").CheckAsync();
        await page.GetByLabel("Notes").FillAsync("Half of it");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator(".done")).ToContainTextAsync("Saved, with less in it");
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Banana");
        await Expect(page.Locator("#live-week")).Not.ToContainTextAsync("Pear");
        await visit.LooksRightAsync(Named("sitting-saved", script, width));
        await Button(page, "Put it back").ClickAsync();
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Pear");

        // One of them didn't agree with them.
        await page.Locator("#live-week").GetByRole(AriaRole.Link, new() { Name = "Log a reaction to Yoghurt" }).ClickAsync();
        await Expect(Food(page, "Yoghurt")).ToBeCheckedAsync();
        await Expect(Food(page, "Pear")).Not.ToBeCheckedAsync();
        await page.GetByLabel("What did you see?").FillAsync("Hives");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Mild" }).CheckAsync();
        await visit.LooksRightAsync(Named("reaction-from-food", script, width));
        await Button(page, "Save").ClickAsync();
        // The sheet closes over the page it was opened on.
        if (script) await Expect(page.Locator("#said")).ToContainTextAsync("Reaction recorded");
        else await Expect(page.Locator("#today")).ToBeVisibleAsync();
        await page.GotoAsync(app.Address + "feeding/reactions");
        await Expect(page.Locator("#live-reactions")).ToContainTextAsync("Yoghurt");
        await visit.LooksRightAsync(Named("reactions-count", script, width));

        await page.GotoAsync(app.Address + "feeding/solids");
        await page.Locator("#live-week").GetByRole(AriaRole.Link, new() { Name = "Yoghurt", Exact = true }).ClickAsync();
        // Any one of them opens them all, and its own time and notes are a press further.
        await Expect(Food(page, "Pear")).ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("sitting-from-food", script, width));
        await page.Locator("a[href*='alone=true']", new() { HasText = "Yoghurt" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("This page changes only Yoghurt");
        await visit.LooksRightAsync(Named("eaten-with", script, width));
        await page.GetByRole(AriaRole.Link, new() { Name = "Add or take off foods" }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("It stays, whatever is changed here");
        await Button(page, "Delete").ClickAsync();
        await Expect(page.Locator("#live-week")).Not.ToContainTextAsync("Yoghurt");
        await Button(page, "Undo").ClickAsync();
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Yoghurt");
    }
}
