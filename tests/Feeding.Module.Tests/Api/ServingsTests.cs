using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

public class ServingsTests(Containers containers)
{
    private const string Sydney = "Australia/Sydney";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<Serving>> ServeAsync(HttpClient api, CreateServingsRequest sent) => [.. (await api.PostAsync<CreateServingsResponse>("servings", sent)).Servings];
    private static async Task<List<Serving>> ListAsync(HttpClient api, string first, string last, string more = "") => [.. (await api.GetAsync<ListServingsResponse>($"servings?first={first}&last={last}{more}")).Servings];

    [Fact]
    public async Task One_sitting_is_recorded_once_and_whole()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (oats, milk, pear) = (await api.FoodAsync("Oats"), await api.FoodAsync("Milk", allergen: true), await api.FoodAsync("Pear"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id, Amount = "2 spoons" }, new MealFood { FoodId = milk.Id } } });
        var sent = new CreateServingsRequest
        {
            ClientId = Rest.NewId(), Time = Rest.At("2026-07-09T21:30Z"), TimeZone = Sydney, Notes = "Loved it", FoodIds = { pear.Id }, MealIds = { porridge.Id },
            NewFoods = { new NewFood { Name = " Kiwi " }, new NewFood { Name = "pear" }, new NewFood { Name = "Egg", Allergen = true } },
        };
        var made = await ServeAsync(api, sent);
        // Half past seven in the morning, and pear only once.
        Assert.Equal(["Egg", "Kiwi", "Pear", "Porridge"], made.Select(s => s.Name).Order());
        Assert.All(made, s => Assert.Equal(("2026-07-10", MealOfDay.Breakfast, "Loved it", sent.Time), (s.Date, s.MealOfDay, s.Notes, s.Time)));
        var meal = made.Single(s => s.HasMealId);
        Assert.Equal(("meal-", porridge.Id), (meal.Id[..5], meal.MealId));
        Assert.Equal([("Oats", "2 spoons"), ("Milk", "")], meal.Foods.Select(f => (f.Name, f.Amount)));
        Assert.Equal(made, await ServeAsync(api, sent));
        Assert.Equal(4, (await ListAsync(api, "2026-07-10", "2026-07-10")).Count);
        Assert.Empty(await ListAsync(api, "2026-07-09", "2026-07-09"));
        // The meal's foods were given too, and the new ones are foods like any other.
        var foods = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.ToDictionary(f => f.Name);
        Assert.Equal((1, true, false, 5), (foods["Milk"].TimesGiven, foods["Egg"].Allergen, foods["Kiwi"].Allergen, foods.Count));
    }

    [Fact]
    public async Task Sent_twice_at_the_same_moment_is_still_once()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var sent = new CreateServingsRequest { ClientId = Rest.NewId(), TimeZone = Sydney, NewFoods = { new NewFood { Name = "Kiwi" } } };
        var all = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ServeAsync(api, sent)));
        Assert.Single(all.Select(s => s.Single().Id).Distinct());
        Assert.Single((await api.GetAsync<ListFoodsResponse>("foods")).Foods);
    }

    [Fact]
    public async Task Anything_wrong_and_none_of_it_is_saved()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        var wrong = new CreateServingsRequest { TimeZone = Sydney, FoodIds = { pear.Id, 99 }, MealIds = { 98 }, NewFoods = { new NewFood { Name = "Kiwi" }, new NewFood { Name = new('x', 201) } }, Time = Rest.Ago(-2) };
        Assert.Equal(["food_ids", "meal_ids", "new_foods", "time"], (await api.RefusedAsync(HttpMethod.Post, "servings", wrong)).Keys.Order());
        Assert.Equal(["food_ids", "time_zone"], (await api.RefusedAsync(HttpMethod.Post, "servings", new CreateServingsRequest())).Keys.Order());
        Assert.Equal(["Pear"], (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Select(f => f.Name));
        Assert.Equal(0, (await api.GetAsync<Food>($"foods/{pear.Id}")).TimesGiven);
        Assert.Equal(["last"], (await api.RefusedAsync(HttpMethod.Get, "servings?first=2026-01-01&last=2026-12-01")).Keys);
    }

    [Theory]
    [InlineData("2026-07-10T13:50Z", "2026-07-10", MealOfDay.Dinner)]
    [InlineData("2026-07-10T14:10Z", "2026-07-11", MealOfDay.Breakfast)]
    // The night the clocks went forward, and the night they went back.
    [InlineData("2026-10-03T13:50Z", "2026-10-03", MealOfDay.Dinner)]
    [InlineData("2026-10-04T12:50Z", "2026-10-04", MealOfDay.Dinner)]
    [InlineData("2026-04-05T13:50Z", "2026-04-05", MealOfDay.Dinner)]
    [InlineData("2026-07-10T02:00Z", "2026-07-10", MealOfDay.Lunch)]
    public async Task The_day_is_the_familys(string at, string date, MealOfDay meal)
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var one = Assert.Single(await ServeAsync(api, new() { Time = Rest.At(at), TimeZone = Sydney, NewFoods = { new NewFood { Name = "Kiwi" } } }));
        Assert.Equal((date, meal), (one.Date, one.MealOfDay));
    }

    [Fact]
    public async Task Changed_deleted_and_restored_with_the_meals_foods()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (oats, milk) = (await api.FoodAsync("Oats"), await api.FoodAsync("Milk"));
        var porridge = await api.PostAsync<Meal>("meals", new Meal { Name = "Porridge", Foods = { new MealFood { FoodId = oats.Id }, new MealFood { FoodId = milk.Id } } });
        var made = Assert.Single(await ServeAsync(api, new() { Time = Rest.At("2026-07-10T02:00Z"), TimeZone = Sydney, MealIds = { porridge.Id } }));
        var stale = made.Clone();
        (made.Time, made.MealOfDay, made.Notes) = (Rest.At("2026-07-08T21:00Z"), MealOfDay.Dinner, "Half of it");
        var changed = await api.PutAsync<Serving>($"servings/{made.Id}?time_zone={Sydney}", made);
        Assert.Equal(("2026-07-09", MealOfDay.Dinner, "Half of it"), (changed.Date, changed.MealOfDay, changed.Notes));
        Assert.Equal("2026-07-09", (await api.GetAsync<Food>($"foods/{milk.Id}")).LastGiven);
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"servings/{made.Id}?time_zone={Sydney}", stale));

        await api.SendAsync<DeleteServingResponse>(HttpMethod.Delete, $"servings/{made.Id}");
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"servings/{made.Id}"));
        Assert.Equal(0, (await api.GetAsync<Food>($"foods/{oats.Id}")).TimesGiven);
        Assert.True(Assert.Single(await ListAsync(api, "2026-07-09", "2026-07-09", "&show_deleted=true")).Deleted);
        Assert.False((await api.PostAsync<Serving>($"servings/{made.Id}:restore")).Deleted);
        Assert.Equal(1, (await api.GetAsync<Food>($"foods/{oats.Id}")).TimesGiven);
        foreach (var id in (string[])["meal-99", "food-99", "food-x", "nonsense", "food-"]) Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"servings/{id}"));
    }

    [Fact]
    public async Task A_day_todays_app_chose_is_kept_and_a_meals_food_isnt_one_of_its_own()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var pear = await api.FoodAsync("Pear");
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            // Its grid ticks a past day with the time it is now.
            db.SolidFoodLogs.Add(new() { FoodId = pear.Id, LogDate = new(2026, 7, 1), LoggedAt = Rest.At("2026-07-10T02:00Z").ToDateTime() });
            await db.SaveChangesAsync(Ct);
        }

        var one = Assert.Single(await ListAsync(api, "2026-07-01", "2026-07-01"));
        Assert.Equal(MealOfDay.Unspecified, one.MealOfDay);
        one.Notes = "Ripe";
        one = await api.PutAsync<Serving>($"servings/{one.Id}?time_zone={Sydney}", one);
        Assert.Equal(("2026-07-01", "Ripe"), (one.Date, one.Notes));
        one.Time = Rest.At("2026-07-10T03:00Z");
        Assert.Equal("2026-07-10", (await api.PutAsync<Serving>($"servings/{one.Id}?time_zone={Sydney}", one)).Date);

        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Fruit", Foods = { new MealFood { FoodId = pear.Id } } });
        await ServeAsync(api, new() { Time = Rest.At("2026-07-12T02:00Z"), TimeZone = Sydney, MealIds = { meal.Id } });
        await using var after = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        var part = await after.SolidFoodLogs.SingleAsync(l => l.MealLogId != null, Ct);
        Assert.Equal(HttpStatusCode.NotFound, await api.StatusAsync(HttpMethod.Get, $"servings/food-{part.Id}"));
        Assert.Single(await ListAsync(api, "2026-07-12", "2026-07-12"));
    }
}
