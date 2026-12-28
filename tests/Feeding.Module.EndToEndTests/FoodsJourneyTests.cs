using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class FoodsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static ILocator Food(IPage page, string name) => page.GetByRole(AriaRole.Checkbox, new() { Name = name, Exact = true });
    private static ILocator Link(IPage page, string name) => page.Locator("main").GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
    /// <summary>The group is only there with the script, and a hidden one isn't found by its role.</summary>
    private static ILocator Tray(IPage page) => page.Locator(".tray");

    private static async Task StockAsync(FeedingApp app)
    {
        // Kinds are made in today's app.
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        var (fruit, grain) = (db.FoodClassifications.Add(new() { Name = "Fruit" }).Entity, db.FoodClassifications.Add(new() { Name = "Grain" }).Entity);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        using var api = await app.ApiAsync();
        foreach (var name in (string[])["Pear", "Apple", "Banana", "Strawberry"]) await api.PostAsync<Food>("foods", new Food { Name = name, Tier = FoodTier.Ingredient, KindIds = { fruit.Id }, EveryDays = 7 });
        var (milk, wheat, egg) = (await api.FoodAsync("Milk", allergen: true), await api.PostAsync<Food>("foods", new Food { Name = "Wheat", Tier = FoodTier.Ingredient, Allergen = true, KindIds = { grain.Id } }), await api.FoodAsync("Egg", allergen: true));
        var (yoghurt, pancakes) = (await api.FoodAsync("Greek yoghurt", from: milk.Id), await api.FoodAsync("Pancakes", from: [milk.Id, wheat.Id, egg.Id]));
        var pear = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Pear");
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = pancakes.Id, Amount = "Two small ones" }, new MealFood { FoodId = yoghurt.Id }, new MealFood { FoodId = pear.Id } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(24 * 20), TimeZone = "UTC", FoodIds = { egg.Id, wheat.Id } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(50), TimeZone = "UTC", FoodIds = { pear.Id }, MealIds = { brunch.Id } });
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Looking_through_foods_and_logging_one_from_there(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/foods");
        await visit.LooksRightAsync(Named("foods-cards", script, width));
        var shows = page.GetByRole(AriaRole.Navigation, new() { Name = "Show" });
        await shows.GetByRole(AriaRole.Link, new() { Name = "Not had yet" }).ClickAsync();
        await Expect(Link(page, "Apple")).ToBeVisibleAsync();
        await Expect(Link(page, "Pear")).ToHaveCountAsync(0);
        await shows.GetByRole(AriaRole.Link, new() { NameRegex = new("^All \\d") }).ClickAsync();
        await Expect(Link(page, "Pear")).ToBeVisibleAsync();

        await page.Locator("summary", new() { HasText = "Filter" }).ClickAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "Meals" }).CheckAsync();
        await visit.LooksRightAsync(Named("foods-filter", script, width));
        await Button(page, "Show").ClickAsync();
        await Expect(Link(page, "Pear")).ToHaveCountAsync(0);
        await Expect(Link(page, "Brunch")).ToBeVisibleAsync();
        await Link(page, "Clear").ClickAsync();
        await Expect(Link(page, "Pear")).ToBeVisibleAsync();

        var views = page.GetByRole(AriaRole.Navigation, new() { Name = "View" });
        await views.GetByRole(AriaRole.Link, new() { Name = "Made from" }).ClickAsync();
        await Expect(page.Locator(".tree li li li", new() { HasText = "Brunch" }).First).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("foods-from", script, width));
        await views.GetByRole(AriaRole.Link, new() { Name = "List" }).ClickAsync();
        await page.GetByRole(AriaRole.Columnheader).GetByRole(AriaRole.Link, new() { Name = "Times" }).ClickAsync();
        await Expect(page.Locator("tbody tr").First).ToContainTextAsync("Pear");
        await visit.LooksRightAsync(Named("foods-list", script, width));

        // From the list to the form with it chosen, and back to the list with the count gone up.
        await page.Locator("tbody tr", new() { HasText = "Pear" }).Locator(".log").First.ClickAsync();
        await Expect(Food(page, "Pear")).ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("foods-log", script, width));
        await Button(page, "Save").ClickAsync();
        if (script) await Expect(page.Locator("#said")).ToContainTextAsync("Pear recorded");
        else await page.GotoAsync(app.Address + "feeding/foods?view=list&sort=-times");
        await Expect(page.Locator("tbody tr").First).ToContainTextAsync("×3");

        await Link(page, "Brunch").ClickAsync();
        await Expect(page.Locator("#live-meal")).ToContainTextAsync("Given once");
        await visit.LooksRightAsync(Named("meal", script, width));
        await Link(page, "Pancakes").ClickAsync();
        await Expect(page.Locator("#live-food")).ToContainTextAsync("in Brunch");
        await visit.LooksRightAsync(Named("food-history", script, width));
    }

    [Fact]
    public async Task Finding_goes_by_either_spelling_and_a_group_folded_away_stays_so()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/foods");
        await visit.ListeningAsync();
        var finder = page.GetByRole(AriaRole.Searchbox);
        foreach (var typed in (string[])["yogurt", "yogh", "Yoghurt"])
        {
            await finder.FillAsync(typed);
            await Expect(Link(page, "Greek yoghurt")).ToBeVisibleAsync();
            await Expect(Link(page, "Pear")).ToBeHiddenAsync();
        }

        await finder.FillAsync("");
        await page.Locator("#shelf-allergens > summary").ClickAsync();
        await Expect(Link(page, "Egg")).ToBeHiddenAsync();
        using var api = await app.ApiAsync();
        await api.FoodAsync("Leek");
        await Expect(Link(page, "Leek")).ToBeVisibleAsync();
        await Expect(Link(page, "Egg")).ToBeHiddenAsync();
        await finder.FillAsync("egg");
        await Expect(Link(page, "Egg")).ToBeVisibleAsync();
    }

    [Theory, InlineData(390, true), InlineData(1280, false)]
    public async Task In_the_picker_what_was_chosen_is_in_sight_and_can_be_taken_out(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await OpenAsync(page, "Solids");
        await Expect(Tray(page)).ToBeHiddenAsync();
        var sheet = page.Locator("dialog.fd-sheet");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Allergens", Exact = true }).ClickAsync();
        await Expect(Food(page, "Banana")).ToBeHiddenAsync();
        await Food(page, "Milk").CheckAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Not had yet", Exact = true }).ClickAsync();
        await Food(page, "Banana").CheckAsync();
        await Expect(Food(page, "Pear")).ToBeHiddenAsync();
        // Still there, whatever's shown.
        await Expect(Tray(page)).ToContainTextAsync("Chosen: 2");
        await visit.LooksRightAsync(Named("picker", true, width));
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Take out Milk" }).ClickAsync();
        await Expect(Tray(page)).ToContainTextAsync("Chosen: 1");
        await Expect(sheet.GetByRole(AriaRole.Button, new() { Name = "Take out Banana" })).ToBeFocusedAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#said")).ToContainTextAsync("Banana recorded");

        // A new meal has a box for how much of each as it's chosen.
        await page.GotoAsync(app.Address + "feeding/meals/new");
        await page.GetByLabel("Name").FillAsync("Smoothie");
        await page.GetByRole(AriaRole.Searchbox).FillAsync("banana");
        await Food(page, "Banana").CheckAsync();
        await page.GetByLabel("Banana", new() { Exact = true }).And(page.GetByRole(AriaRole.Textbox)).FillAsync("Half");
        await visit.LooksRightAsync(Named("meal-new", true, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator(".done")).ToContainTextAsync("Saved");
        using var api = await app.ApiAsync();
        Assert.Equal("Half", (await api.GetAsync<ListMealsResponse>("meals")).Meals.Single(m => m.Name == "Smoothie").Foods.Single().Amount);
    }
}
