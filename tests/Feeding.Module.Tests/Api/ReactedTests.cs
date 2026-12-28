using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

/// <summary>Giving something again after a reaction to it is a question, asked by the API itself: never a ban, and never let by in silence.</summary>
public class ReactedTests(Containers containers)
{
    private const string Yes = "even_if_reacted";

    private static PlannedMeal Lunch(string version, IEnumerable<int> foods, IEnumerable<int> meals, params int[] yes) => new()
    {
        Date = "2026-07-02", MealOfDay = MealOfDay.Lunch, Version = version, EvenIfReacted = { yes },
        Items = { foods.Select(f => new PlannedItem { FoodId = f }), meals.Select(m => new PlannedItem { MealId = m }) },
    };

    private static Meal Of(string name, params int[] foods) => new() { Name = name, Foods = { foods.Select(f => new MealFood { FoodId = f }) } };

    [Fact]
    public async Task Planning_it_asks_and_a_yes_is_only_to_what_was_named()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, pear) = ((await api.FoodAsync("Egg", allergen: true)).Id, (await api.FoodAsync("Pear")).Id);
        var omelette = (await api.FoodAsync("Omelette", from: egg)).Id;
        var brunch = (await api.PostAsync<Meal>("meals", Of("Brunch", omelette, pear))).Id;
        await FoodsTests.ReactedAsync(app, egg);
        Task<Dictionary<string, string>> AskedAsync(PlannedMeal meal) => api.RefusedAsync(HttpMethod.Put, "plans", meal);

        var asked = await AskedAsync(Lunch("", [egg, pear], []));
        Assert.Equal(("A reaction to Egg is recorded. Ask your doctor before giving it again.", $"{egg}"), (asked["items"], asked[Yes]));
        asked = await AskedAsync(Lunch("", [omelette], []));
        Assert.Equal(("A reaction to Egg is recorded, and it counts for Omelette too. Ask your doctor before giving it again.", $"{omelette}"), (asked["items"], asked[Yes]));
        asked = await AskedAsync(Lunch("", [], [brunch]));
        Assert.StartsWith("Brunch has Omelette in it. A reaction to Egg is recorded", asked["items"]);
        Assert.Equal($"{omelette}", asked[Yes]);
        // Yes to one, with another beside it: asked again, about both.
        asked = await AskedAsync(Lunch("", [egg, omelette], [], egg));
        Assert.Contains("Omelette", asked["items"]);
        Assert.Equal($"{egg},{omelette}", asked[Yes]);
        Assert.Empty((await api.GetAsync<ListPlannedMealsResponse>("plans?first=2026-07-01&last=2026-07-14")).PlannedMeals);

        var set = await api.PutAsync<PlannedMeal>("plans", Lunch("", [egg], [brunch], egg, omelette));
        Assert.Equal((2, 0), (set.Items.Count, set.EvenIfReacted.Count));
        // What's there already isn't asked about again, nor is taking any of it away.
        set = await api.PutAsync<PlannedMeal>("plans", Lunch(set.Version, [egg, pear], [brunch]));
        set = await api.PutAsync<PlannedMeal>("plans", Lunch(set.Version, [egg], []));
        Assert.Equal(["Egg"], set.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Putting_it_in_a_meal_asks_and_leaving_it_there_doesnt()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, milk, pear) = ((await api.FoodAsync("Egg", allergen: true)).Id, (await api.FoodAsync("Milk", allergen: true)).Id, (await api.FoodAsync("Pear")).Id);
        var before = await api.PostAsync<Meal>("meals", Of("Custard", milk, pear));
        await FoodsTests.ReactedAsync(app, milk);
        await FoodsTests.ReactedAsync(app, egg);

        // In it since before the reaction.
        before.Foods.RemoveAt(1);
        before.Notes = "Cold";
        before = await api.PutAsync<Meal>($"meals/{before.Id}", before);
        before.Foods.Add(new MealFood { FoodId = egg });
        var asked = await api.RefusedAsync(HttpMethod.Put, $"meals/{before.Id}", before);
        Assert.Equal(("A reaction to Egg is recorded. Ask your doctor before giving it again.", $"{egg}"), (asked["foods"], asked[Yes]));
        before.EvenIfReacted.Add(egg);
        Assert.Equal((2, 0), (await api.PutAsync<Meal>($"meals/{before.Id}", before)) is var saved ? (saved.Foods.Count, saved.EvenIfReacted.Count) : default);

        var made = Of("Pudding", milk, egg, pear);
        (made.ClientId, asked) = (Rest.NewId(), await api.RefusedAsync(HttpMethod.Post, "meals", made));
        Assert.Contains("Egg, Milk", asked["foods"]);
        Assert.Contains("giving them again", asked["foods"]);
        Assert.Equal($"{egg},{milk}", asked[Yes]);
        // What's wrong is said before what's asked.
        Assert.Equal(["name"], (await api.RefusedAsync(HttpMethod.Post, "meals", Of("", egg))).Keys);
        made.EvenIfReacted.Add([egg, milk]);
        var once = await api.PostAsync<Meal>("meals", made);
        made.EvenIfReacted.Clear();
        Assert.Equal(once.Id, (await api.PostAsync<Meal>("meals", made)).Id);
    }

    [Fact]
    public async Task A_name_with_it_in_asks_when_nothing_else_says_so()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await api.FoodAsync("Egg", allergen: true);
        await FoodsTests.ReactedAsync(app, egg.Id);
        var eggs = new Food { Name = "Scrambled eggs", Tier = FoodTier.Food };
        var asked = await api.RefusedAsync(HttpMethod.Post, "foods", eggs);
        Assert.Equal(("The name has Egg in it. A reaction to Egg is recorded. Ask your doctor before giving it again. If this is made from Egg, say so here too.", $"{egg.Id}"), (asked["name"], asked[Yes]));
        // Saying so is an answer, and from then on it's asked about whenever it would be given.
        var from = eggs.Clone();
        from.MadeFrom.Add(egg.Id);
        Assert.Equal(FoodState.Reacted, (await api.PostAsync<Food>("foods", from)).State);
        eggs.Name = "Egg noodles";
        eggs.EvenIfReacted.Add(egg.Id);
        var made = await api.PostAsync<Food>("foods", eggs);
        Assert.Empty(made.EvenIfReacted);
        // Only a new name is asked about, and never the food's own.
        made.EveryDays = 3;
        made = await api.PutAsync<Food>($"foods/{made.Id}", made);
        made.Name = "Soup with egg";
        Assert.Equal([Yes, "name"], (await api.RefusedAsync(HttpMethod.Put, $"foods/{made.Id}", made)).Keys.Order());
        egg.Name = "Eggs";
        await api.PutAsync<Food>($"foods/{egg.Id}", egg);
    }

    [Fact]
    public async Task What_was_eaten_and_what_came_of_it_are_never_refused()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = (await api.FoodAsync("Egg", allergen: true)).Id;
        await FoodsTests.ReactedAsync(app, egg);
        var given = await api.PostAsync<CreateServingsResponse>("servings", new CreateServingsRequest { TimeZone = "UTC", FoodIds = { egg }, NewFoods = { new NewFood { Name = "Egg sandwich" } } });
        Assert.Equal(2, given.Servings.Count);
        await api.PostAsync<Reaction>("reactions?time_zone=UTC", new Reaction { Description = "Hives", Severity = ReactionSeverity.Mild, FoodIds = { egg } });
    }
}
