using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class SolidsJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    private static ILocator Food(IPage page, string name) => page.GetByRole(AriaRole.Checkbox, new() { Name = name });
    private static ILocator Finder(IPage page) => page.GetByRole(AriaRole.Searchbox);

    /// <summary>Fruit and others, so that each kind is folded away under its own name.</summary>
    private static async Task StockAsync(FeedingApp app)
    {
        // Kinds are made in today's app.
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(TestContext.Current.CancellationToken);
        var fruit = db.FoodClassifications.Add(new() { Name = "Fruit" }).Entity;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        using var api = await app.ApiAsync();
        foreach (var name in (string[])["Pear", "Apple", "Banana", "Açaí"]) await api.PostAsync<Food>("foods", new Food { Name = name, Tier = FoodTier.Food, KindIds = { fruit.Id } });
        await api.FoodAsync("Egg", allergen: true);
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task From_a_plan_to_a_reaction(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;

        // Plan it.
        await page.GotoAsync(app.Address + "feeding/solids/plan");
        await visit.LooksRightAsync(Named("plan", script, width));
        await page.GetByRole(AriaRole.Link, new() { Name = "Dinner, Today" }).ClickAsync();
        await Food(page, "Banana").CheckAsync();
        await visit.LooksRightAsync(Named("plan-meal", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#live-plan")).ToContainTextAsync("Banana");

        // Log it from today, with something else and something new.
        await page.GotoAsync(app.Address + "feeding/today");
        await Expect(page.Locator("#live-now")).ToContainTextAsync("Today, dinner");
        await visit.LooksRightAsync(Named("today-planned", script, width));
        await OpenAsync(page, "Solids");
        await Expect(Food(page, "Banana")).ToBeVisibleAsync();
        await Food(page, "Banana").CheckAsync();
        if (script)
        {
            await Finder(page).FillAsync("acai");
            await Expect(Food(page, "Açaí")).ToBeVisibleAsync();
            await Expect(Food(page, "Banana")).ToBeHiddenAsync();
            // Enter finds, and doesn't save.
            await Finder(page).PressAsync("Enter");
            await Food(page, "Açaí").CheckAsync();
            await Finder(page).FillAsync("kiwi");
            await Expect(page.Locator(".sift [role=status]")).ToHaveTextAsync("None called that");
            await Expect(page.Locator(".add-new")).ToHaveTextAsync("Add “kiwi”");
            await Finder(page).FillAsync("");
            await Expect(Food(page, "Banana")).ToBeCheckedAsync();
        }
        else
        {
            await Expect(Finder(page)).ToBeHiddenAsync();
            await Food(page, "Açaí").CheckAsync();
        }

        await page.GetByLabel("Something new").FillAsync("Kiwi");
        await visit.LooksRightAsync(Named("solids-log", script, width));
        await Button(page, "Save").ClickAsync();
        if (script) await Expect(page.Locator("#said")).ToContainTextAsync("and Kiwi recorded");
        await Expect(page.Locator("#live-now")).ToContainTextAsync("Kiwi");
        await Expect(page.Locator("#live-now")).Not.ToContainTextAsync("Today, dinner");

        await page.GotoAsync(app.Address + "feeding/solids");
        await Expect(page.Locator("#live-week")).ToContainTextAsync("Kiwi");
        await visit.LooksRightAsync(Named("solids", script, width));

        // It didn't agree with them.
        await page.GetByRole(AriaRole.Link, new() { Name = "Record a reaction" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Phone 000" })).ToBeInViewportAsync();
        await page.GetByLabel("What did you see?").FillAsync("Hives");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Moderate" }).CheckAsync();
        await Food(page, "Kiwi").CheckAsync();
        await visit.LooksRightAsync(Named("reaction", script, width));
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#live-day")).ToContainTextAsync("Hives");
        await page.GotoAsync(app.Address + "feeding/reactions");
        await Expect(page.Locator("#live-reactions")).ToContainTextAsync("Kiwi");
        await visit.LooksRightAsync(Named("reactions", script, width));

        await page.GotoAsync(app.Address + "feeding/foods");
        await visit.LooksRightAsync(Named("foods", script, width));
        await page.GetByRole(AriaRole.Link, new() { Name = "Kiwi", Exact = true }).ClickAsync();
        await Expect(page.Locator("main")).ToContainTextAsync("Ask your doctor before giving it again");
        await visit.LooksRightAsync(Named("food", script, width));
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Planning_what_was_reacted_to_is_asked_about_and_can_be_said_yes_to(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        using var api = await app.ApiAsync();
        var egg = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Single(f => f.Name == "Egg").Id;
        await api.FoodAsync("Omelette", from: egg);
        await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg } });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        var (sure, wrong) = (page.GetByRole(AriaRole.Checkbox, new() { Name = "Save it anyway" }), page.Locator("#food_ids-error"));

        await page.GotoAsync($"{app.Address}feeding/solids/plan");
        await page.GetByRole(AriaRole.Link, new() { Name = "Dinner, Today" }).ClickAsync();
        await Expect(sure).ToHaveCountAsync(0);
        await Food(page, "Egg").CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(wrong).ToHaveTextAsync("A reaction to Egg is recorded. Ask your doctor before giving it again.");
        await Expect(wrong).ToBeInViewportAsync();
        await Expect(page.GetByText("Nothing is saved yet.")).ToBeInViewportAsync();
        await Expect(sure).Not.ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("plan-reacted", script, width));

        // Save pressed twice with Space is no yes: the second goes to whatever has the focus when the question comes up.
        await Button(page, "Save").FocusAsync();
        await sure.EvaluateAsync("box => box.dataset.before = ''");
        await page.Keyboard.PressAsync(" ");
        await Expect(page.Locator("[name=even_if_reacted_ids]:not([data-before])")).ToHaveCountAsync(1);
        await Expect(page.Locator("[data-land]:focus")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync(" ");
        await Expect(sure).Not.ToBeCheckedAsync();

        // Yes to egg isn't yes to an omelette.
        await YesAsync(sure);
        await Food(page, "Omelette").CheckAsync();
        await Button(page, "Save").ClickAsync();
        await Expect(wrong).ToContainTextAsync("counts for Omelette too");
        await Expect(sure).Not.ToBeCheckedAsync();
        await visit.LooksRightAsync(Named("plan-reacted-both", script, width));
        await YesAsync(sure);
        await Button(page, "Save").ClickAsync();
        await Expect(page.Locator("#live-plan")).ToContainTextAsync("Omelette");
    }

    [Fact]
    public async Task The_reaction_panel_says_when_to_phone_and_finding_lasts_through_a_refresh()
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        await using var visit = await Visit.StartAsync(Browsers, app, true, 390, false);
        var page = visit.Page;
        await OpenAsync(page, "Reaction");
        await Expect(page.Locator("#log").GetByRole(AriaRole.Heading, new() { Name = "Phone 000" })).ToBeVisibleAsync();

        await page.GotoAsync(app.Address + "feeding/foods");
        await visit.ListeningAsync();
        await Finder(page).FillAsync("pea");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Apple", Exact = true })).ToBeHiddenAsync();
        using var api = await app.ApiAsync();
        await api.FoodAsync("Peach");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Peach", Exact = true })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Apple", Exact = true })).ToBeHiddenAsync();
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task A_day_in_the_grid_is_ticked_in_two_taps(bool script, int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        await StockAsync(app);
        using var api = await app.ApiAsync();
        foreach (var name in (string[])["Peanut", "Milk", "Wheat"]) await api.FoodAsync(name, allergen: true);
        var foods = (await api.GetAsync<ListFoodsResponse>("foods")).Foods;
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(30), TimeZone = "UTC", FoodIds = { foods.Single(f => f.Name == "Pear").Id, foods.Single(f => f.Name == "Milk").Id } });
        await using var visit = await Visit.StartAsync(Browsers, app, script, width, dark);
        var page = visit.Page;
        await page.GotoAsync(app.Address + "feeding/solids");
        await visit.LooksRightAsync(Named("solids-grid", script, width));
        var today = page.Locator($"tr[data-food='{foods.Single(f => f.Name == "Egg").Id}'] td").First;
        await today.GetByRole(AriaRole.Link).ClickAsync();
        await Expect(page.GetByText("Log Egg, today")).ToBeVisibleAsync();
        await Expect(Finder(page)).ToBeHiddenAsync();
        await visit.LooksRightAsync(Named("solids-short", script, width));
        await page.GetByText("Add more, or change the time").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Checkbox, new() { Name = "Egg", Exact = true })).ToBeCheckedAsync();
        if (script)
        {
            // The phone's own way of showing a date doesn't say that it's today.
            await Expect(page.Locator("[data-on]")).ToHaveTextAsync("Today");
            var day = DateOnly.ParseExact(await page.Locator("[name=date]").InputValueAsync(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            await page.Locator("[name=date]").FillAsync(day.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            await Expect(page.Locator("[data-on]")).ToHaveTextAsync("Yesterday");
            // What it says when it's folded is what's in it.
            await page.Locator("[name=time]").FillAsync("08:15");
            await Expect(page.Locator("summary [data-at]")).ToHaveTextAsync("08:15");
            await page.Locator("[name=date]").FillAsync(DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }

        await visit.LooksRightAsync(Named("solids-short-more", script, width));
        await Button(page, "Save").ClickAsync();
        if (!script) await page.GotoAsync(app.Address + "feeding/solids");
        await Expect(page.Locator($"tr[data-food='{foods.Single(f => f.Name == "Egg").Id}'] [data-given]")).ToHaveCountAsync(1);
    }
}
