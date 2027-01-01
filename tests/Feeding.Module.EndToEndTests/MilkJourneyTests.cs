using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

/// <summary>Short logging and food with milk: on a phone and a desktop, light and dark, with scripts and as a plain form. Pictures where FEEDING_SHOTS says.</summary>
public class MilkJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    [Theory]
    [InlineData(true, 390, false), InlineData(false, 390, true), InlineData(true, 1440, true), InlineData(false, 1440, false)]
    public async Task Basic_with_another_milk_then_with_the_food(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        var cows = (await api.GetAsync<ListMilksResponse>("milks")).UsualFoodId;
        if (cows == 0) cows = (await api.FoodAsync("Cow's Milk")).Id;
        var pear = await api.FoodAsync("Pear");
        await app.TurnAsync(Switches.OtherMilk, true);
        await app.SetAsync("feeding.feeds_logged", "basic");
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        var look = $"{width}-{(dark ? "dark" : "light")}";

        await OpenAsync(page, "Feed");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Breast" }).UncheckAsync();
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Other milk" }).CheckAsync();
        await page.GetByLabel("Other milk, mL", new() { Exact = true }).FillAsync("110");
        await visit.LooksRightAsync("feed-basic-" + look);
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#today")).ToContainTextAsync("Cow's Milk 110 mL");
        await visit.LooksRightAsync("today-other-" + look);

        await app.SetAsync("feeding.feeds_logged", "food");
        await page.GotoAsync(app.Address + $"feeding/log/solids?food={pear.Id}");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Formula" }).CheckAsync();
        await page.GetByLabel("Formula, mL", new() { Exact = true }).FillAsync("60");
        await visit.LooksRightAsync("food-and-milk-" + look);
        await page.Locator("form .btns .btn.p").First.ClickAsync();
        // The other milk a moment ago is on the same line when it was the same minute.
        await Expect(page.Locator("#today")).ToContainTextAsync(new System.Text.RegularExpressions.Regex("Pear, (Cow's Milk 110 mL, )?Formula 60 mL"));
        await visit.LooksRightAsync("today-with-food-" + look);
    }
}
