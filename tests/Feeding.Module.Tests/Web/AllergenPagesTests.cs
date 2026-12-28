using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Module.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Web;

/// <summary>What must hold about allergens on every page, however the foods came to be as they are.</summary>
public class AllergenPagesTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => LocalTimes.DayOf(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(Sydney));

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, $"--Home:TimeZone={Sydney}");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static Task ServeAsync(HttpClient api, double hoursAgo, params int[] foods) =>
        api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.Ago(hoursAgo), TimeZone = Sydney, FoodIds = { foods } });
    private static Task ReactAsync(HttpClient api, params int[] foods) =>
        api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Description = "Hives", Severity = ReactionSeverity.Severe, FoodIds = { foods } });
    private static async Task<Dictionary<string, FoodState>> FoodsAsync(HttpClient api) => (await api.GetAsync<ListFoodsResponse>($"foods?time_zone={Sydney}")).Foods.ToDictionary(f => f.Name, f => f.State);

    [Fact]
    public async Task A_reaction_to_yoghurt_is_one_to_milk_and_all_thats_made_from_it_on_every_page()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var milk = await api.FoodAsync("Milk", allergen: true);
        var yoghurt = await api.FoodAsync("Yoghurt", from: milk.Id);
        var cheese = await api.PostAsync<Food>("foods", new Food { Name = "Cheese", Tier = FoodTier.Food, EveryDays = 3, MadeFrom = { milk.Id } });
        await ServeAsync(api, 24 * 30, milk.Id, cheese.Id, yoghurt.Id);
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Toastie", Foods = { new MealFood { FoodId = cheese.Id } } });
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = $"{Today:yyyy-MM-dd}", MealOfDay = MealOfDay.Dinner, Items = { new PlannedItem { FoodId = milk.Id }, new PlannedItem { MealId = meal.Id } } });
        await ReactAsync(api, yoghurt.Id);
        Assert.All(await FoodsAsync(api), f => Assert.Equal(FoodState.Reacted, f.Value));
        Assert.True((await api.GetAsync<Meal>($"meals/{meal.Id}")).Reacted);
        Assert.All((await api.GetAsync<ListPlannedMealsResponse>($"plans?first={Today:yyyy-MM-dd}&last={Today:yyyy-MM-dd}")).PlannedMeals[0].Items, i => Assert.True(i.Reacted));
        foreach (var path in (string[])["today", "solids", "foods", $"foods/{milk.Id}", $"foods/{cheese.Id}", "log/solids", $"solids/plan/{Today:yyyy-MM-dd}/lunch"])
            Assert.DoesNotMatch("Overdue|Due today|Due soon", Browsing.Words(await browser.PageAsync("/feeding/" + path)));
    }

    [Fact]
    public async Task A_food_deleted_and_added_again_is_still_the_one_reacted_to()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var peanut = await api.FoodAsync("Peanut", allergen: true);
        await ReactAsync(api, peanut.Id);
        using (await api.DeleteAsync($"/feeding/v1/foods/{peanut.Id}", Ct)) { }
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/solids"), "log-solids", ("new_food", "peanut"), ("new_allergen", "true"));
        Assert.Equal(FoodState.Reacted, (await FoodsAsync(api))["peanut"]);
        Assert.Contains("Reaction recorded", Browsing.Words(await browser.PageAsync("/feeding/solids")));
    }

    /// <summary>The question is by the field, its box is there only then and never ticked for them, and a yes is only to the foods it named.</summary>
    [Fact]
    public async Task What_was_reacted_to_is_asked_about_before_its_planned_put_in_a_meal_or_named_again()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, milk, pear) = ((await api.FoodAsync("Egg", allergen: true)).Id, (await api.FoodAsync("Milk", allergen: true)).Id, (await api.FoodAsync("Pear")).Id);
        await ReactAsync(api, egg, milk);
        static string Asked(string html) => Regex.Match(html, "<input[^>]*name=\"even_if_reacted_ids\"[^>]*>").Value;
        foreach (var (at, form, name) in (ValueTuple<string, string, string?>[])[($"solids/plan/{Today:yyyy-MM-dd}/lunch", "plan", null), ("meals/new", "recipe", "Brunch")])
        {
            var page = await browser.PageAsync("/feeding/" + at);
            Assert.Equal("", Asked(page));
            using var first = await browser.SubmitAsync(page, form, ("name", name), ("food_ids", $"{egg},{pear}"));
            var html = await first.Content.ReadAsStringAsync(Ct);
            Assert.Matches("id=\"food_ids-error\"[^>]*>A reaction to Egg is recorded. Ask your doctor before giving it again", html);
            Assert.Contains($"value=\"{egg}\"", Asked(html));
            Assert.DoesNotContain(" checked", Asked(html));
            Assert.DoesNotContain("data-fresh", Browsing.Inside(html));
            // Yes, but with milk as well.
            using var second = await browser.SubmitAsync(html, form, ("food_ids", $"{egg},{milk},{pear}"), ("even_if_reacted_ids", $"{egg}"));
            html = await second.Content.ReadAsStringAsync(Ct);
            Assert.Contains("A reaction to Egg, Milk is recorded", Browsing.Words(html));
            Assert.Contains($"value=\"{egg},{milk}\"", Asked(html));
            Assert.DoesNotContain(" checked", Asked(html));
            using var third = await browser.SubmitAsync(html, form, ("even_if_reacted_ids", $"{egg},{milk}"));
            Assert.Equal(HttpStatusCode.Redirect, third.StatusCode);
        }

        // Open again with it in: nothing's asked.
        var meal = Assert.Single((await api.GetAsync<ListMealsResponse>("meals")).Meals);
        using var noted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/meals/{meal.Id}"), "recipe", ("notes", "Cold"));
        Assert.Equal(HttpStatusCode.Redirect, noted.StatusCode);

        using var named = await browser.SubmitAsync(await browser.PageAsync("/feeding/foods/new"), "food", ("name", "Scrambled eggs"));
        var asked = await named.Content.ReadAsStringAsync(Ct);
        Assert.Matches("id=\"name-error\"[^>]*>The name has Egg in it", asked);
        using var sure = await browser.SubmitAsync(asked, "food", ("even_if_reacted_ids", $"{egg}"));
        Assert.Equal(HttpStatusCode.Redirect, sure.StatusCode);
    }

    /// <summary>Save pressed twice, with a yes: the first did it, and the second isn't someone else's change.</summary>
    [Fact]
    public async Task A_yes_sent_twice_is_one_change()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var (egg, pear) = ((await api.FoodAsync("Egg", allergen: true)).Id, (await api.FoodAsync("Pear")).Id);
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Lunch box", Foods = { new MealFood { FoodId = pear } } });
        await ReactAsync(api, egg);
        var page = await browser.PageAsync($"/feeding/meals/{meal.Id}");
        for (var n = 0; n < 2; n++)
        {
            using var saved = await browser.SubmitAsync(page, "recipe", ("food_ids", $"{egg},{pear}"), ("even_if_reacted_ids", $"{egg}"));
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        }
    }

    [Fact]
    public async Task Almonds_are_an_allergen_though_tree_nuts_are_deleted()
    {
        var (app, _, api) = await OpenAsync();
        await using var _a = app;
        var nuts = await api.FoodAsync("Tree nuts", allergen: true);
        var almond = await api.FoodAsync("Almond", true, nuts.Id);
        await ServeAsync(api, 24 * 30, almond.Id);
        using (await api.DeleteAsync($"/feeding/v1/foods/{nuts.Id}", Ct)) { }
        var left = Assert.Single((await api.GetAsync<ListAllergensResponse>($"allergens?time_zone={Sydney}")).Allergens);
        Assert.Equal(("Almond", FoodState.Overdue), (left.Name, left.State));
    }

    [Fact]
    public async Task Two_of_one_name_from_todays_app_can_each_be_changed()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        int yoghurt, lunch;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            var foods = new[] { "Yoghurt", "yoghurt" }.Select(n => db.SolidFoods.Add(new() { Name = n }).Entity).ToList();
            var meals = foods.Select(f => db.Meals.Add(new() { Name = "Lunch box", Components = [new() { Food = f }] }).Entity).ToList();
            await db.SaveChangesAsync(Ct);
            (yoghurt, lunch) = (foods[0].Id, meals[0].Id);
        }

        using var ticked = await browser.SubmitAsync(await browser.PageAsync($"/feeding/foods/{yoghurt}"), "food", ("allergen", "true"));
        using var noted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/meals/{lunch}"), "recipe", ("notes", "Cold"));
        Assert.Equal((HttpStatusCode.Redirect, HttpStatusCode.Redirect), (ticked.StatusCode, noted.StatusCode));
        Assert.True((await api.GetAsync<Food>($"foods/{yoghurt}")).Allergen);
        Assert.Equal("Cold", (await api.GetAsync<Meal>($"meals/{lunch}")).Notes);
        // But a new name still can't be one that's taken.
        await api.FoodAsync("Egg");
        using var taken = await browser.SubmitAsync(await browser.PageAsync($"/feeding/foods/{yoghurt}"), "food", ("name", "Egg"));
        Assert.Contains("already a food called Egg", await taken.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_reaction_with_no_food_says_nothing_has_stopped()
    {
        var (app, browser, _) = await OpenAsync();
        await using var _a = app;
        using var saved = await browser.SubmitAsync(await browser.PageAsync("/feeding/log/reaction"), "log-reaction", ("severity", "1"), ("description", "Rash"));
        Assert.Contains("No food chosen, so reminders carry on", Browsing.Words(await browser.PageAsync("/feeding/reactions")));
    }

    [Fact]
    public async Task Adding_a_food_or_a_meal_twice_over_is_adding_it_once()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var egg = await api.FoodAsync("Egg");
        foreach (var (at, form, name) in (ValueTuple<string, string, string>[])[("foods", "food", "Kiwi"), ("meals", "recipe", "Brunch")])
        {
            var page = await browser.PageAsync($"/feeding/{at}/new");
            for (var n = 0; n < 2; n++)
            {
                using var saved = await browser.SubmitAsync(page, form, ("name", name), ("food_ids", $"{egg.Id}"));
                Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
            }
        }

        Assert.Equal(2, (await FoodsAsync(api)).Count);
        Assert.Single((await api.GetAsync<ListMealsResponse>("meals")).Meals);
    }
}
