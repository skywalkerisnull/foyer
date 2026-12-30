using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>What today's app had and this didn't, and what it lost its place over.</summary>
public class ParityJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static ILocator Link(IPage page, string name) => page.Locator("main").GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
    private static Task<int> PlaceAsync(IPage page) => page.EvaluateAsync<int>("() => Math.round(window.feedingScrolls().scrollTop)");

    /// <summary>
    /// Pressed from the middle of what there is to scroll, so the place isn't an end that anything would be at. The place is what it was as it was pressed: a press that has to be tried again, as while one page
    /// changes into the next, is scrolled for by Playwright itself.
    /// </summary>
    private static async Task<int> PressAsync(IPage page, bool script, ILocator row, ILocator link)
    {
        if (script)
        {
            await page.EvaluateAsync("() => window.addEventListener('click', () => { window.pressedAt = Math.round(window.feedingScrolls().scrollTop); }, { capture: true, once: true })");
            await row.EvaluateAsync("el => el.scrollIntoView({ block: 'center' })");
        }

        await link.ClickAsync();
        if (!script) return 0;
        var at = await page.EvaluateAsync<int>("() => window.pressedAt");
        Assert.True(at > 200, $"{at}: too short to tell.");
        return at;
    }

    private static async Task StayedAsync(IPage page, int was)
    {
        try
        {
            await page.WaitForFunctionAsync("was => Math.abs(window.feedingScrolls().scrollTop - was) < 120", was);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"It was at {was}, and came back at {await PlaceAsync(page)}.");
        }

        await Expect(page.Locator("div.done")).ToBeInViewportAsync();
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task A_food_changed_from_the_list_comes_back_to_it_as_it_was(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        for (var n = 10; n < 60; n++) await api.PostAsync<Food>("foods", new Food { Name = $"Food {n}", Tier = FoodTier.Food, Allergen = n % 5 != 0 });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/foods?view=list&show=allergens");
        if (script) await page.Locator(".finds > .sift input").FillAsync("food");
        var place = await PressAsync(page, script, Link(page, "Food 36"), Link(page, "Food 36"));
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("Food 36 b");
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("div.done")).ToContainTextAsync("Saved");
        Assert.Contains("view=list&show=allergens", page.Url, StringComparison.Ordinal);
        await Expect(Link(page, "Food 35")).ToHaveCountAsync(0);
        if (script)
        {
            await StayedAsync(page, place);
            await Expect(page.Locator(".finds > .sift input")).ToHaveValueAsync("food");
        }

        place = await PressAsync(page, script, Link(page, "Food 41"), Link(page, "Food 41"));
        await Button(page, "Delete").ClickAsync();
        await Expect(page.Locator("div.done")).ToContainTextAsync("Food deleted");
        await Expect(Link(page, "Food 41")).ToHaveCountAsync(0);
        if (script) await StayedAsync(page, place);
        await visit.LooksRightAsync(Named("parity-food-deleted", script, width));
        await Button(page, "Undo").ClickAsync();
        await Expect(Link(page, "Food 41")).ToHaveCountAsync(1);
        Assert.Contains("view=list&show=allergens", page.Url, StringComparison.Ordinal);
        if (script) await StayedAsync(page, place);
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task A_record_deleted_from_the_timeline_leaves_it_there_and_can_be_read_and_put_back(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        for (var n = 0; n < 60; n++) await api.PostAsync<Feed>("feeds", new Feed { Formula = true, FormulaMl = 60 + n, Time = Rest.Ago(1 + n * 2.5), Notes = $"Note {n}" });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/timeline?view=list&days=7");
        var row = page.Locator(".li", new() { HasText = "95 mL" });
        var days = await page.Locator("#live-days section[data-day]").CountAsync();
        var place = await PressAsync(page, script, row, row.GetByRole(AriaRole.Link));
        await Expect(page.Locator(".which")).ToContainTextAsync("95 mL");
        await Expect(page.Locator("button.saves")).ToHaveTextAsync("Save changes");
        await visit.LooksRightAsync(Named("parity-which", script, width));
        await Button(page, "Delete").ClickAsync();
        await Expect(page.Locator("div.done")).ToContainTextAsync("Feed deleted");
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.Locator("#live-days section[data-day]")).ToHaveCountAsync(days);
        if (script) await StayedAsync(page, place);
        await visit.LooksRightAsync(Named("parity-timeline-deleted", script, width));

        await Link(page, "Show what's been deleted").ClickAsync();
        await row.GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page.Locator(".read")).ToContainTextAsync("Note 35");
        await visit.LooksRightAsync(Named("parity-deleted", script, width));
        await Button(page, "Restore").ClickAsync();
        await Expect(page.Locator("div.done")).ToContainTextAsync("Restored");
        await Expect(row).ToHaveCountAsync(1);
        await Expect(row).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex("\\bwas\\b"));
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task The_small_things_are_there(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var egg = await api.PostAsync<Food>("foods", new Food { Name = "Egg", Tier = FoodTier.Ingredient, Allergen = true, EveryDays = 3 });
        var milk = await api.PostAsync<Food>("foods", new Food { Name = "Milk", Tier = FoodTier.Ingredient, Allergen = true });
        var pancakes = await api.FoodAsync("Pancakes", from: [egg.Id, milk.Id]);
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pancakes.Id }, new MealFood { FoodId = milk.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(24 * 6), TimeZone = "UTC", FoodIds = { egg.Id }, MealIds = { brunch.Id } });
        await api.PostAsync<Feed>("feeds", new Feed { Breast = true, VitaminD = true, Time = Rest.Ago(26) });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;

        await page.GotoAsync(app.Address + "feeding/log/nappy");
        await page.Locator("label", new() { Has = page.Locator("[name=dirty][value='1']") }).ClickAsync();
        await page.Locator("label.alarm").ClickAsync();
        await Expect(page.Locator(".alarm .mark")).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("parity-blood", script, width));

        await page.GotoAsync(app.Address + "feeding/log/measurement");
        await Expect(page.Locator("button.saves")).ToHaveTextAsync(script ? "Save weight" : "Save measurement");
        if (script)
        {
            await Button(page, "Length").ClickAsync();
            await Expect(page.Locator("button.saves")).ToHaveTextAsync("Save measurements");
        }

        await visit.LooksRightAsync(Named("parity-save", script, width));

        await page.GotoAsync(app.Address + "feeding/vitamin-d");
        // A press says which day it is, with a script or without one.
        await page.Locator(".days li button").Nth(9).ClickAsync();
        await Expect(page.Locator(".which-day:popover-open")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^[A-Z][a-z]+day \\d+ [A-Z][a-z]+: not given$"));
        await Expect(page.Locator(".which-day:popover-open")).ToBeInViewportAsync(new() { Ratio = 1 });
        await visit.LooksRightAsync(Named("parity-vitamin-d", script, width));

        await page.GotoAsync(app.Address + "feeding/solids");
        await Expect(page.Locator(".grid td[data-due]")).ToHaveCountAsync(1);
        await page.Locator(".grid td[data-due]").ScrollIntoViewIfNeededAsync();
        await visit.LooksRightAsync(Named("parity-overdue", script, width));

        await page.GotoAsync(app.Address + "feeding/foods?view=from");
        await Expect(page.Locator(".web circle.from")).ToHaveCountAsync(2);
        await page.Locator(".web").ScrollIntoViewIfNeededAsync();
        await visit.LooksRightAsync(Named("parity-made-from", script, width));

        await page.GotoAsync(app.Address + $"feeding/meals/{brunch.Id}");
        await Expect(page.Locator("#live-meal")).ToContainTextAsync("Given once");
        await visit.LooksRightAsync(Named("parity-meal", script, width));
        await page.GotoAsync(app.Address + "feeding/events");
        await Expect(page.Locator(".under")).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("parity-events", script, width));
    }
}
