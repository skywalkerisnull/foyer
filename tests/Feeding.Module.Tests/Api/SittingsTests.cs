using System.Net;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

public class SittingsTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static readonly string Lunch = "2026-07-10T02:00Z";

    private static async Task<List<Serving>> ServeAsync(HttpClient api, CreateServingsRequest sent) => [.. (await api.PostAsync<CreateServingsResponse>("servings", sent)).Servings];
    private static Task<Sitting> SittingAsync(HttpClient api, string id) => api.GetAsync<Sitting>($"sittings/{id}");
    private static Task<Food> FoodAsync(HttpClient api, Food of) => api.GetAsync<Food>($"foods/{of.Id}?time_zone={Sydney}");
    private static IEnumerable<string> Names(Sitting of) => of.Servings.Select(s => s.Name).Order();

    /// <summary>As it is, to be sent back changed.</summary>
    private static UpdateSittingRequest Again(Sitting s)
    {
        var again = new UpdateSittingRequest
        {
            Id = s.Id, Version = s.Version, Time = s.Time, TimeZone = Sydney, MealOfDay = s.MealOfDay,
            FoodIds = { s.Servings.Where(o => !o.HasMealId).Select(o => o.Foods[0].FoodId) }, MealIds = { s.Servings.Where(o => o.HasMealId).Select(o => o.MealId) },
        };
        if (s.HasNotes) again.Notes = s.Notes;
        return again;
    }

    [Fact]
    public async Task What_was_eaten_together_is_changed_as_one_and_what_was_taken_off_comes_back()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (oats, milk, pear, ham) = (await api.FoodAsync("Oats"), await api.FoodAsync("Milk", allergen: true), await api.FoodAsync("Pear"), await api.FoodAsync("Ham"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id }, new MealFood { FoodId = milk.Id, Amount = "A cup" } } });
        var made = await ServeAsync(api, new() { Time = Rest.At(Lunch), TimeZone = Sydney, FoodIds = { pear.Id }, MealIds = { porridge.Id }, Notes = "Loved it" });
        // At the same time, but another meal; and the same meal, a minute later.
        await ServeAsync(api, new() { Time = Rest.At(Lunch), TimeZone = Sydney, MealOfDay = MealOfDay.Snack, FoodIds = { ham.Id } });
        await ServeAsync(api, new() { Time = Rest.At("2026-07-10T02:01Z"), TimeZone = Sydney, FoodIds = { ham.Id } });
        var pears = made.Single(s => !s.HasMealId).Id;
        var was = await SittingAsync(api, pears);
        Assert.Equal(["Pear", "Porridge"], Names(was));
        Assert.Equal((pears, "2026-07-10", MealOfDay.Lunch, "Loved it"), (was.Id, was.Date, was.MealOfDay, was.Notes));
        Assert.Equal(was.Version, (await SittingAsync(api, made.Single(s => s.HasMealId).Id)).Version);

        // The porridge and the pear weren't, the ham was, and something new; the evening before.
        var change = Again(was);
        (change.Time, change.MealOfDay, change.Notes) = (Rest.At("2026-07-09T08:00Z"), MealOfDay.Dinner, "Half");
        change.FoodIds.Clear();
        change.MealIds.Clear();
        change.FoodIds.Add(ham.Id);
        change.NewFoods.Add(new NewFood { Name = "Egg", Allergen = true });
        var now = await api.PutAsync<Sitting>($"sittings/{pears}", change);
        Assert.Equal(["Egg", "Ham"], Names(now));
        Assert.All(now.Servings, s => Assert.Equal(("2026-07-09", MealOfDay.Dinner, "Half", change.Time), (s.Date, s.MealOfDay, s.Notes, s.Time)));
        Assert.Equal((0, 0), ((await FoodAsync(api, milk)).TimesGiven, (await FoodAsync(api, pear)).TimesGiven));
        // The one it was asked for by is gone, and still says which it was.
        Assert.Contains(now.Id, now.Servings.Select(s => s.Id));
        Assert.Equal(now, await SittingAsync(api, pears));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"sittings/{pears}", change));

        // Both come back at once, into what they were part of, and only once.
        var back = await api.PostAsync<Sitting>($"sittings/{pears}:restore");
        Assert.Equal(["Egg", "Ham", "Pear", "Porridge"], Names(back));
        Assert.Equal([("Oats", ""), ("Milk", "A cup")], back.Servings.Single(s => s.HasMealId).Foods.Select(f => (f.Name, f.Amount)));
        Assert.Equal(back.Version, (await api.PostAsync<Sitting>($"sittings/{pears}:restore")).Version);
        Assert.Equal((1, "2026-07-09"), ((await FoodAsync(api, milk)).TimesGiven, (await FoodAsync(api, milk)).LastGiven));

        // All of it goes, and all of it comes back.
        await api.SendAsync<DeleteSittingResponse>(HttpMethod.Delete, $"sittings/{pears}");
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"sittings/{pears}"));
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Delete, $"sittings/{pears}"));
        Assert.Equal(0, (await FoodAsync(api, milk)).TimesGiven);
        Assert.Equal(2, (await FoodAsync(api, ham)).TimesGiven);
        Assert.Equal(["Egg", "Ham", "Pear", "Porridge"], Names(await api.PostAsync<Sitting>($"sittings/{pears}:restore")));
        foreach (var id in (string[])["food-999", "meal-999", "nonsense"])
            foreach (var (method, path) in (ValueTuple<HttpMethod, string>[])[(HttpMethod.Get, id), (HttpMethod.Delete, id), (HttpMethod.Post, id + ":restore")]) Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(method, "sittings/" + path));
    }

    [Fact]
    public async Task Anything_wrong_and_nothing_in_it_changes()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (pear, ham) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"));
        var id = (await ServeAsync(api, new() { Time = Rest.At(Lunch), TimeZone = Sydney, FoodIds = { pear.Id, ham.Id } }))[0].Id;
        var was = await SittingAsync(api, id);
        var wrong = Again(was);
        wrong.FoodIds.Remove(ham.Id);
        wrong.FoodIds.Add(999);
        wrong.MealIds.Add(998);
        (wrong.Time, wrong.Notes, wrong.TimeZone) = (Rest.Ago(-2), new('x', 501), "Nowhere");
        wrong.NewFoods.Add([new NewFood { Name = "Kiwi" }, new NewFood { Name = new('x', 201) }]);
        Assert.Equal(["food_ids", "meal_ids", "new_foods", "notes", "time", "time_zone"], (await api.RefusedAsync(HttpMethod.Put, $"sittings/{id}", wrong)).Keys.Order());
        var none = Again(was);
        none.FoodIds.Clear();
        Assert.Equal("Choose what was eaten, or delete it.", (await api.RefusedAsync(HttpMethod.Put, $"sittings/{id}", none))["food_ids"]);
        none.Version = "";
        Assert.Equal(["version"], (await api.RefusedAsync(HttpMethod.Put, $"sittings/{id}", none)).Keys);
        Assert.Equal(was, await SittingAsync(api, id));
        Assert.Equal(["Ham", "Pear"], (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Select(f => f.Name).Order());

        // Deleted from the list of foods since, it was still eaten; but it can't be added to another.
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{ham.Id}");
        var kept = Again(await SittingAsync(api, id));
        kept.Notes = "Ripe";
        Assert.Equal(["Ham", "Pear"], Names(await api.PutAsync<Sitting>($"sittings/{id}", kept)));
        var other = Again(await SittingAsync(api, (await ServeAsync(api, new() { Time = Rest.At("2026-07-11T02:00Z"), TimeZone = Sydney, FoodIds = { pear.Id } }))[0].Id));
        other.FoodIds.Add(ham.Id);
        Assert.Equal(["food_ids"], (await api.RefusedAsync(HttpMethod.Put, $"sittings/{other.Id}", other)).Keys);
    }

    [Fact]
    public async Task Each_keeps_its_own_notes_and_whats_already_there_isnt_added_twice()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (pear, ham) = (await api.FoodAsync("Pear"), await api.FoodAsync("Ham"));
        var made = await ServeAsync(api, new() { Time = Rest.At(Lunch), TimeZone = Sydney, FoodIds = { pear.Id, ham.Id } });
        var one = made.Single(s => s.Name == "Pear");
        one.Notes = "Ripe";
        await api.PutAsync<Serving>($"servings/{one.Id}?time_zone={Sydney}", one);
        var was = await SittingAsync(api, one.Id);
        Assert.False(was.HasNotes);
        var change = Again(was);
        change.MealOfDay = MealOfDay.Snack;
        // Named again as something new, though it's left out of the list.
        change.FoodIds.Remove(pear.Id);
        change.NewFoods.Add(new NewFood { Name = " pear" });
        var now = await api.PutAsync<Sitting>($"sittings/{one.Id}", change);
        Assert.Equal([("Ham", "", MealOfDay.Snack), ("Pear", "Ripe", MealOfDay.Snack)], now.Servings.OrderBy(s => s.Name).Select(s => (s.Name, s.Notes, s.MealOfDay)));
        Assert.Equal(made.Select(s => s.Id).Order(), now.Servings.Select(s => s.Id).Order());
        change = Again(now);
        change.Notes = "";
        Assert.All((await api.PutAsync<Sitting>($"sittings/{one.Id}", change)).Servings, s => Assert.Equal("", s.Notes));
    }

    [Fact]
    public async Task Of_changes_at_the_same_moment_one_is_made()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var foods = new List<Food>();
        for (var i = 0; i < 5; i++) foods.Add(await api.FoodAsync($"Food {i}"));
        var made = await ServeAsync(api, new() { Time = Rest.At(Lunch), TimeZone = Sydney, FoodIds = { foods.Take(2).Select(f => f.Id) } });
        var was = await SittingAsync(api, made[0].Id);
        // Asked for by one of its servings and by the other, and each moves it.
        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
        {
            var change = Again(was);
            (change.Id, change.Time) = (made[i % 2].Id, Rest.At($"2026-07-10T03:0{i}Z"));
            change.FoodIds.Add(foods[2 + i % 3].Id);
            return api.StatusAsync(HttpMethod.Put, $"sittings/{change.Id}", change);
        }));
        Assert.Equal([HttpStatusCode.OK, .. Enumerable.Repeat(HttpStatusCode.Conflict, 5)], answers.Order());
        var now = await SittingAsync(api, made[0].Id);
        Assert.Equal((3, now.Version), (now.Servings.Count, (await SittingAsync(api, made[1].Id)).Version));
    }

    /// <summary>A reaction is to a food, and not to one time it was had. When it was had still has to be right beside it.</summary>
    [Fact]
    public async Task A_reaction_stays_and_when_the_food_was_had_is_right_however_the_sitting_is_changed()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, pear) = (await api.FoodAsync("Egg", allergen: true), await api.FoodAsync("Pear"));
        var omelette = await api.FoodAsync("Omelette", from: egg.Id);
        var brunch = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = omelette.Id } } });
        await ServeAsync(api, new() { Time = Rest.At("2026-07-01T02:00Z"), TimeZone = Sydney, FoodIds = { omelette.Id } });
        var id = (await ServeAsync(api, new() { Time = Rest.At(Lunch), TimeZone = Sydney, FoodIds = { pear.Id }, MealIds = { brunch.Id } })).Single(s => s.HasMealId).Id;
        var reaction = await api.PostAsync<Reaction>($"reactions?time_zone={Sydney}", new Reaction { Time = Rest.At("2026-07-10T02:20Z"), Description = "Hives", Severity = ReactionSeverity.Moderate, FoodIds = { omelette.Id } });
        async Task IsAsync(string last, int times)
        {
            var food = await FoodAsync(api, omelette);
            Assert.Equal((last, times, FoodState.Reacted), (food.LastGiven, food.TimesGiven, food.State));
            Assert.Equal(FoodState.Reacted, (await FoodAsync(api, egg)).State);
            Assert.Equal(reaction, Assert.Single((await api.GetAsync<ListReactionsResponse>("reactions")).Reactions));
        }

        await IsAsync("2026-07-10", 2);
        // It was the day before.
        var change = Again(await SittingAsync(api, id));
        change.Time = Rest.At("2026-07-09T02:00Z");
        await api.PutAsync<Sitting>($"sittings/{id}", change);
        await IsAsync("2026-07-09", 2);
        // It wasn't had then at all.
        change = Again(await SittingAsync(api, id));
        change.MealIds.Clear();
        await api.PutAsync<Sitting>($"sittings/{id}", change);
        await IsAsync("2026-07-01", 1);
        await api.PostAsync<Sitting>($"sittings/{id}:restore");
        await IsAsync("2026-07-09", 2);
        await api.SendAsync<DeleteSittingResponse>(HttpMethod.Delete, $"sittings/{id}");
        await IsAsync("2026-07-01", 1);
        await api.PostAsync<Sitting>($"sittings/{id}:restore");
        await IsAsync("2026-07-09", 2);
    }
}
