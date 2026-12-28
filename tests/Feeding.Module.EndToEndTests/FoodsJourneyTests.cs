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

        // Beside the rest where there's room, and always open there.
        if (width < 1000) await page.Locator("summary", new() { HasText = "Filter" }).ClickAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "Meals" }).CheckAsync();
        await visit.LooksRightAsync(Named("foods-filter", script, width));
        // With the script each choice is shown as it's made.
        if (!script) await Button(page, "Show").ClickAsync();
        await Expect(Link(page, "Pear")).ToHaveCountAsync(0);
        await Expect(Link(page, "Brunch")).ToBeVisibleAsync();
        await Link(page, "Clear").ClickAsync();
        await Expect(Link(page, "Pear")).ToBeVisibleAsync();

        var views = page.GetByRole(AriaRole.Navigation, new() { Name = "View" });
        await views.GetByRole(AriaRole.Link, new() { Name = "Made from" }).ClickAsync();
        await Expect(page.Locator(".tree li li li", new() { HasText = "Brunch" }).First).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named("foods-from", script, width));
        // Pressed in the drawing, its details open, and it can be logged there and then.
        await page.Locator(".web").GetByRole(AriaRole.Link, new() { NameRegex = new("^Pancakes:") }).ClickAsync();
        var details = page.Locator("#live-of");
        await Expect(details).ToContainTextAsync("Pancakes");
        await Expect(page.Locator(".edge.lit")).ToHaveCountAsync(4);
        await Expect(details.GetByRole(AriaRole.Button, new() { Name = "Log now" })).ToBeInViewportAsync();
        await visit.LooksRightAsync(Named("foods-chosen", script, width));
        await details.GetByRole(AriaRole.Button, new() { Name = "Log now" }).ClickAsync();
        await Expect(page.Locator(".done")).ToContainTextAsync("Pancakes recorded");
        await Expect(details).ToContainTextAsync("Pancakes");
        await visit.LooksRightAsync(Named("foods-logged", script, width));
        await Button(page, "Undo").ClickAsync();
        await Expect(page.Locator(".done")).ToContainTextAsync("Taken off again");
        await details.GetByRole(AriaRole.Link, new() { Name = "Close Pancakes" }).ClickAsync();
        await Expect(details).ToBeHiddenAsync();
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

    [Theory, InlineData(390, false), InlineData(1280, true)]
    public async Task Each_filter_is_shown_at_once_and_the_page_keeps_its_place(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/foods?view=from");
        await visit.ListeningAsync();
        await page.EvaluateAsync("window.same = document.querySelector('.fd.finds')");
        if (width < 1000) await page.Locator("summary", new() { HasText = "Filter" }).ClickAsync();
        await Expect(Button(page, "Show")).ToBeHiddenAsync();
        var fruit = page.GetByRole(AriaRole.Checkbox, new() { NameRegex = new("^Fruit") });
        await fruit.CheckAsync();
        // Four, and the meal with a pear in it. The rest are dimmed where they are.
        await Expect(page.Locator("#live-count")).ToHaveTextAsync("5 of 10: 4 foods, 1 meal");
        await Expect(page.Locator(".web .node.dim")).ToHaveCountAsync(5);
        await Expect(fruit).ToBeFocusedAsync();
        await page.GetByLabel("Meant to be given").SelectOptionAsync("7");
        await Expect(page.Locator("#live-count")).ToHaveTextAsync("4 of 10: 4 foods, 0 meals");
        await Expect(page.Locator("#live-on")).ToHaveTextAsync(": 2 on");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("view=from&kind=\\d+&every=7$"));
        // The drawing scrolls by itself, and stays where it was when something in it is pressed.
        await page.EvaluateAsync("document.querySelector('.drawn .over').scrollLeft = 20");
        var left = await page.EvaluateAsync<double>("document.querySelector('.drawn .over').scrollLeft");
        if (width < 800) Assert.Equal(20, left);
        await page.Locator(".web .node[aria-label^='Banana']").FocusAsync();
        left = await page.EvaluateAsync<double>("document.querySelector('.drawn .over').scrollLeft");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.Locator("#live-of")).ToContainTextAsync("Banana");
        await Expect(page.Locator(".web .node[aria-label^='Banana']")).ToBeFocusedAsync();
        // Its details aren't over it.
        await page.WaitForFunctionAsync("() => document.querySelector('.web [aria-current] rect').getBoundingClientRect().bottom < document.querySelector('#live-of section').getBoundingClientRect().top");
        Assert.Equal(left, await page.EvaluateAsync<double>("document.querySelector('.drawn .over').scrollLeft"));
        // What's typed to find something counts here too, and stays from view to view.
        await page.GetByRole(AriaRole.Searchbox).FillAsync("brunch");
        await Expect(page.Locator(".web .node:not(.no)")).ToHaveCountAsync(1);
        Assert.True(await page.EvaluateAsync<bool>("window.same === document.querySelector('.fd.finds')"));
        await page.GetByRole(AriaRole.Navigation, new() { Name = "View" }).GetByRole(AriaRole.Link, new() { Name = "Cards" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Searchbox)).ToHaveValueAsync("brunch");
        await Expect(Link(page, "Banana")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_second_quick_press_doesnt_log_it_twice()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        using var api = await app.ApiAsync();
        var foods = (await api.GetAsync<ListFoodsResponse>("foods")).Foods;
        // A food each: the second would be answered with what the first had just logged.
        foreach (var (script, name) in (ValueTuple<bool, string>[])[(true, "Apple"), (false, "Banana")])
        {
            var id = foods.Single(f => f.Name == name).Id;
            await using var visit = await Visit.StartAsync(Browsers, app, script, 390, false);
            var page = visit.Page;
            await page.GotoAsync($"{app.Address}feeding/foods/{id}");
            await visit.LooksRightAsync(Named("food-now", script, 390));
            // What it is and what to do with it come first, and the form to change it after.
            foreach (var first in (ILocator[])[page.Locator("#live-food .state"), Link(page, "Edit"), Link(page, "Make a meal of it"), Button(page, "Log now")]) await Expect(first).ToBeInViewportAsync(new() { Ratio = 1 });
            await Link(page, "Edit").ClickAsync();
            await Expect(page.GetByLabel("Name", new() { Exact = true })).ToBeInViewportAsync();
            await Button(page, "Log now").DblClickAsync();
            await Expect(page.Locator(".done")).ToContainTextAsync(name + " recorded");
            await visit.LooksRightAsync(Named("food-logged", script, 390));
            Assert.Equal(1, (await api.GetAsync<Food>($"foods/{id}")).TimesGiven);
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_phone_shows_as_many_foods_at_once_as_the_app_before(bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        List<int> ids = [];
        foreach (var name in (string[])["Oats", "Milk", "Egg", "Cheese", "Peanuts", "Almond", "Wheat", "Sesame", "Salmon", "Prawn"]) ids.Add((await api.FoodAsync(name, allergen: true)).Id);
        foreach (var (name, at) in (ValueTuple<string, int>[])[("Porridge", 0), ("Pumpkin mash", 3)]) await api.PostAsync<Meal>("meals", new Meal { Name = name, Foods = { new MealFood { FoodId = ids[at] }, new MealFood { FoodId = ids[at + 1] } } });
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(25), TimeZone = "UTC", FoodIds = { ids } });
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/foods");
        await Expect(page.GetByRole(AriaRole.Searchbox)).ToBeVisibleAsync();
        await visit.LooksRightAsync(Named(dark ? "foods-many-dark" : "foods-many", true, 390));
        // It showed two meals and four foods whole, above the tabs, on a screen a little taller than this.
        var whole = await page.EvaluateAsync<int>("[...document.querySelectorAll('.fc')].filter(c => c.getBoundingClientRect().bottom <= document.getElementById('main').getBoundingClientRect().bottom).length");
        Assert.True(whole >= 6, $"{whole} shown whole");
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
        // A new one taken out takes its tick with it: the next in its box is another food.
        var newer = page.Locator("#log .new input[type=checkbox]").First;
        await sheet.GetByRole(AriaRole.Searchbox).FillAsync("Peanut paste");
        await Button(page, "Add \u201cPeanut paste\u201d").ClickAsync();
        await newer.CheckAsync(new() { Force = true });
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Take out Peanut paste" }).ClickAsync();
        await sheet.GetByRole(AriaRole.Searchbox).FillAsync("Rice");
        await Button(page, "Add \u201cRice\u201d").ClickAsync();
        await Expect(newer).Not.ToBeCheckedAsync();
        // Nor when its name is rubbed out.
        await newer.CheckAsync(new() { Force = true });
        await page.Locator("#log [name^=new_food]").First.FillAsync("");
        await page.Locator("#log [name=notes]").FocusAsync();
        await Expect(newer).Not.ToBeCheckedAsync();
        await page.Locator("#log [name^=new_food]").First.FillAsync("Rice");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Take out Rice" }).ClickAsync();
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
