using System.Net;
using Feeding.Contracts.V1;

namespace Feeding.Module.Tests.Api;

public class MealsTests(Containers containers)
{
    [Fact]
    public async Task Added_once_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (oats, milk, pear) = (await FoodsTests.FoodAsync(api, "Oats"), await FoodsTests.FoodAsync(api, "Milk", allergen: true), await FoodsTests.FoodAsync(api, "Pear"));
        var sent = new Meal { Name = "Porridge", Notes = "Thick", ClientId = Rest.NewId(), Foods = { new MealFood { FoodId = oats.Id, Amount = "2 spoons" }, new MealFood { FoodId = milk.Id } } };
        var made = await api.PostAsync<Meal>("meals", sent);
        Assert.Equal(made, await api.PostAsync<Meal>("meals", sent));
        Assert.Equal([("Oats", "2 spoons", false), ("Milk", "", true)], made.Foods.Select(f => (f.Name, f.Amount, f.Allergen)));
        var stale = made.Clone();
        made.Foods.RemoveAt(0);
        made.Foods.Add(new MealFood { FoodId = pear.Id, Amount = "Half" });
        var changed = await api.PutAsync<Meal>($"meals/{made.Id}", made);
        Assert.Equal([("Milk", ""), ("Pear", "Half")], changed.Foods.Select(f => (f.Name, f.Amount)));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"meals/{made.Id}", stale));
        Assert.Equal([made.Id], (await api.GetAsync<Food>($"foods/{pear.Id}")).MealIds);
        await api.SendAsync<DeleteMealResponse>(HttpMethod.Delete, $"meals/{made.Id}");
        Assert.Empty((await api.GetAsync<ListMealsResponse>("meals")).Meals);
        Assert.True(Assert.Single((await api.GetAsync<ListMealsResponse>("meals?show_deleted=true")).Meals).Deleted);
        Assert.False((await api.PostAsync<Meal>($"meals/{made.Id}:restore")).Deleted);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["foods", "name"], (await api.RefusedAsync(HttpMethod.Post, "meals", new Meal())).Keys.Order());
        var egg = await FoodsTests.FoodAsync(api, "Egg");
        Assert.Equal(["foods"], (await api.RefusedAsync(HttpMethod.Post, "meals", new Meal { Name = "Eggs", Foods = { new MealFood { FoodId = egg.Id }, new MealFood { FoodId = egg.Id } } })).Keys);
        Assert.Equal(["foods"], (await api.RefusedAsync(HttpMethod.Post, "meals", new Meal { Name = "Eggs", Foods = { new MealFood { FoodId = 99 } } })).Keys);
    }

    [Fact]
    public async Task A_food_deleted_since_stays_in_it_and_is_said_to_be()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var (egg, ham) = (await FoodsTests.FoodAsync(api, "Egg"), await FoodsTests.FoodAsync(api, "Ham"));
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = egg.Id }, new MealFood { FoodId = ham.Id } } });
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{ham.Id}");
        var now = await api.GetAsync<Meal>($"meals/{meal.Id}");
        Assert.Equal([("Egg", false), ("Ham", true)], now.Foods.Select(f => (f.Name, f.Deleted)));
        now.Notes = "On Sundays";
        Assert.Equal(2, (await api.PutAsync<Meal>($"meals/{meal.Id}", now)).Foods.Count);
        Assert.Equal(["foods"], (await api.RefusedAsync(HttpMethod.Post, "meals", new Meal { Name = "Ham", Foods = { new MealFood { FoodId = ham.Id } } })).Keys);
    }
}
