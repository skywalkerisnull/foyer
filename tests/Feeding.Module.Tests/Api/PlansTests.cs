using System.Net;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

public class PlansTests(Containers containers)
{
    private static async Task<List<PlannedMeal>> ListAsync(HttpClient api) => [.. (await api.GetAsync<ListPlannedMealsResponse>("plans?first=2026-07-01&last=2026-07-14")).PlannedMeals];
    private static PlannedMeal Lunch(string version, params PlannedItem[] items) => new() { Date = "2026-07-02", MealOfDay = MealOfDay.Lunch, Version = version, Items = { items } };

    [Fact]
    public async Task A_days_meal_is_set_changed_and_cleared()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, pear) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Pear"));
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id } } });
        PlannedItem Food(int id) => new() { FoodId = id };
        var set = await api.PutAsync<PlannedMeal>("plans", Lunch("", Food(pear.Id), new PlannedItem { MealId = brunch.Id }));
        Assert.Equal(["Pear", "Brunch"], set.Items.Select(i => i.Name));
        await api.PutAsync<PlannedMeal>("plans", new PlannedMeal { Date = "2026-07-02", MealOfDay = MealOfDay.Breakfast, Items = { Food(pear.Id) } });
        Assert.Equal([MealOfDay.Breakfast, MealOfDay.Lunch], (await ListAsync(api)).Select(m => m.MealOfDay));

        // Someone who hadn't seen it is told; the same again is only that.
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, "plans", Lunch("", Food(egg.Id))));
        Assert.Equal(set, await api.PutAsync<PlannedMeal>("plans", Lunch("", Food(pear.Id), new PlannedItem { MealId = brunch.Id })));
        var changed = await api.PutAsync<PlannedMeal>("plans", Lunch(set.Version, Food(egg.Id), Food(pear.Id)));
        Assert.Equal(["Egg", "Pear"], changed.Items.Select(i => i.Name).Order());
        Assert.NotEqual(set.Version, changed.Version);
        var none = await api.PutAsync<PlannedMeal>("plans", Lunch(changed.Version));
        Assert.Equal((0, ""), (none.Items.Count, none.Version));
        Assert.Equal([MealOfDay.Breakfast], (await ListAsync(api)).Select(m => m.MealOfDay));
    }

    [Fact]
    public async Task It_says_what_was_given_and_what_was_reacted_to()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, pear) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Pear"));
        var omelette = await api.FoodAsync("Omelette", from: egg.Id);
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = omelette.Id } } });
        await api.PutAsync<PlannedMeal>("plans", Lunch("", new PlannedItem { FoodId = pear.Id }, new PlannedItem { MealId = brunch.Id }));
        await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { Time = Rest.At("2026-07-02T08:00Z"), TimeZone = "Australia/Sydney", FoodIds = { pear.Id } });
        await FoodsTests.ReactedAsync(app, egg.Id);
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{pear.Id}");
        Assert.Equal([("Pear", true, false, true), ("Brunch", false, true, false)], Assert.Single(await ListAsync(api)).Items.Select(i => (i.Name, i.Given, i.Reacted, i.Deleted)));
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["date", "items", "meal_of_day"], (await api.RefusedAsync(HttpMethod.Put, "plans", new PlannedMeal { Date = "02/07/2026", Items = { new PlannedItem { FoodId = 99 } } })).Keys.Order());
        var pear = await api.FoodAsync("Pear");
        foreach (var items in (PlannedItem[][])[[new()], [new() { FoodId = pear.Id, MealId = 1 }], [new() { FoodId = pear.Id }, new() { FoodId = pear.Id }]])
            Assert.Equal(["items"], (await api.RefusedAsync(HttpMethod.Put, "plans", Lunch("", items))).Keys);
        Assert.Equal(["last"], (await api.RefusedAsync(HttpMethod.Get, "plans?first=2026-07-01&last=2027-07-14")).Keys);
    }
}
