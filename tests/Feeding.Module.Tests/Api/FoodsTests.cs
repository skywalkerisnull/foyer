using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Food = Feeding.Contracts.V1.Food;
using FoodState = Feeding.Contracts.V1.FoodState;
using FoodTier = Feeding.Contracts.V1.FoodTier;
using Meal = Feeding.Contracts.V1.Meal;

namespace Feeding.Module.Tests.Api;

public class FoodsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>As today's app records it.</summary>
    internal static async Task GivenAsync(FeedingApp app, int food, int daysAgo, bool deleted = false)
    {
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        db.SolidFoodLogs.Add(new() { FoodId = food, LogDate = Today.AddDays(-daysAgo), LoggedAt = DateTime.UtcNow.AddDays(-daysAgo), IsDeleted = deleted });
        await db.SaveChangesAsync(Ct);
    }

    internal static async Task ReactedAsync(FeedingApp app, params int[] foods)
    {
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct);
        db.FoodReactions.Add(new() { ReactionDate = Today, Description = "Hives", SuspectedFoods = await db.SolidFoods.Where(f => foods.Contains(f.Id)).ToListAsync(Ct) });
        await db.SaveChangesAsync(Ct);
    }

    internal static Task<Food> FoodAsync(HttpClient api, string name, bool allergen = false, params int[] from) =>
        api.PostAsync<Food>("foods", new Food { Name = name, Tier = from.Length > 0 ? FoodTier.Food : FoodTier.Ingredient, Allergen = allergen, MadeFrom = { from } });

    [Fact]
    public async Task Added_once_changed_deleted_and_restored()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var wheat = await FoodAsync(api, "Wheat", allergen: true);
        var sent = new Food { Name = " Toast ", Tier = FoodTier.Food, EveryDays = 3, MadeFrom = { wheat.Id }, ClientId = Rest.NewId() };
        var made = await api.PostAsync<Food>("foods", sent);
        Assert.Equal(made, await api.PostAsync<Food>("foods", sent));
        Assert.Equal(("Toast", 3, false, FoodState.NotYet), (made.Name, made.EveryDays, made.Allergen, made.State));
        Assert.Equal([made.Id], (await api.GetAsync<Food>($"foods/{wheat.Id}")).UsedIn);
        var stale = made.Clone();
        (made.Name, made.Allergen) = ("Bread", true);
        made.ClearEveryDays();
        made.MadeFrom.Clear();
        var changed = await api.PutAsync<Food>($"foods/{made.Id}", made);
        Assert.Equal(("Bread", true, false, 0, 7), (changed.Name, changed.Allergen, changed.HasEveryDays, changed.MadeFrom.Count, changed.UsualEveryDays));
        Assert.Equal(HttpStatusCode.Conflict, await api.StatusAsync(HttpMethod.Put, $"foods/{made.Id}", stale));
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{made.Id}");
        Assert.Equal(["Wheat"], (await api.GetAsync<ListFoodsResponse>("foods")).Foods.Select(f => f.Name));
        Assert.Equal(["Bread", "Wheat"], (await api.GetAsync<ListFoodsResponse>("foods?show_deleted=true")).Foods.Select(f => f.Name));
        Assert.False((await api.PostAsync<Food>($"foods/{made.Id}:restore")).Deleted);
    }

    [Fact]
    public async Task Bad_input_is_refused_naming_each_field()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["every_days", "kind_ids", "made_from", "name", "tier"], (await api.RefusedAsync(HttpMethod.Post, "foods", new Food { Name = " ", EveryDays = 400, KindIds = { 99 }, MadeFrom = { 99 } })).Keys.Order());
        var egg = await FoodAsync(api, "Egg");
        Assert.Equal("There's already a food called egg.", (await api.RefusedAsync(HttpMethod.Post, "foods", new Food { Name = "egg", Tier = FoodTier.Food }))["name"]);
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{egg.Id}");
        // One that's deleted gives its name up, until it's wanted back.
        await FoodAsync(api, "Egg");
        Assert.Equal(["name"], (await api.RefusedAsync(HttpMethod.Post, $"foods/{egg.Id}:restore")).Keys);
    }

    [Fact]
    public async Task Nothing_is_made_from_itself_however_far_round()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var wheat = await FoodAsync(api, "Wheat");
        var bread = await FoodAsync(api, "Bread", from: wheat.Id);
        var toast = await FoodAsync(api, "Toast", from: bread.Id);
        wheat.MadeFrom.Add(toast.Id);
        Assert.Equal("Toast is made from this.", (await api.RefusedAsync(HttpMethod.Put, $"foods/{wheat.Id}", wheat))["made_from"]);
        wheat.MadeFrom[0] = wheat.Id;
        Assert.Equal(["made_from"], (await api.RefusedAsync(HttpMethod.Put, $"foods/{wheat.Id}", wheat)).Keys);
    }

    [Fact]
    public async Task An_allergen_is_due_by_when_anything_made_from_it_was_given()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var milk = await FoodAsync(api, "Milk", allergen: true);
        var yoghurt = await FoodAsync(api, "Yoghurt", allergen: true, milk.Id);
        var egg = await FoodAsync(api, "Egg", allergen: true);
        await FoodAsync(api, "Soy", allergen: true);
        await GivenAsync(app, milk.Id, 20);
        await GivenAsync(app, yoghurt.Id, 1);
        await GivenAsync(app, egg.Id, 9);
        await GivenAsync(app, egg.Id, 0, deleted: true);
        var all = (await api.GetAsync<ListAllergensResponse>("allergens")).Allergens.ToDictionary(a => a.Name);
        Assert.Equal(["Egg", "Milk", "Soy"], all.Keys.Order());
        Assert.Equal((FoodState.Overdue, 7, $"{Today.AddDays(-2):yyyy-MM-dd}"), (all["Egg"].State, all["Egg"].EveryDays, all["Egg"].DueDate));
        Assert.Equal((FoodState.Fine, 1, $"{Today.AddDays(-1):yyyy-MM-dd}"), (all["Milk"].State, all["Milk"].TimesThisWeek, all["Milk"].LastGiven));
        Assert.Equal(["Yoghurt", "Milk"], all["Milk"].Foods.Select(f => f.Name));
        Assert.Equal(FoodState.NotYet, all["Soy"].State);
        // The same of the foods themselves: milk was had yesterday, in the yoghurt.
        var foods = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.ToDictionary(f => f.Name);
        Assert.Equal((FoodState.Fine, 1, $"{Today.AddDays(-20):yyyy-MM-dd}", $"{Today.AddDays(-1):yyyy-MM-dd}"), (foods["Milk"].State, foods["Milk"].TimesGiven, foods["Milk"].LastGiven, foods["Milk"].LastHad));
        Assert.Equal((FoodState.Overdue, false), (foods["Egg"].State, foods["Yoghurt"].HasUsualEveryDays));
    }

    [Fact]
    public async Task A_reaction_stops_it_ever_being_due()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await FoodAsync(api, "Egg", allergen: true);
        var milk = await FoodAsync(api, "Milk", allergen: true);
        var omelette = await FoodAsync(api, "Omelette", from: [egg.Id, milk.Id]);
        await GivenAsync(app, omelette.Id, 30);
        await ReactedAsync(app, egg.Id);
        var all = (await api.GetAsync<ListAllergensResponse>("allergens")).Allergens.ToDictionary(a => a.Name);
        Assert.Equal((FoodState.Reacted, "", FoodState.Overdue), (all["Egg"].State, all["Egg"].DueDate, all["Milk"].State));
        Assert.Equal(FoodState.Reacted, (await api.GetAsync<Food>($"foods/{omelette.Id}")).State);
        var meal = await api.PostAsync<Meal>("meals", new Meal { Name = "Brunch", Foods = { new MealFood { FoodId = omelette.Id } } });
        Assert.True(meal.Reacted);
    }

    [Fact]
    public async Task Today_is_the_familys()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal(["time_zone"], (await api.RefusedAsync(HttpMethod.Get, "foods?time_zone=Mars")).Keys);
        var egg = await FoodAsync(api, "Egg", allergen: true);
        await GivenAsync(app, egg.Id, 7);
        // Between these two there's always a day's difference.
        var states = new HashSet<FoodState>();
        foreach (var zone in (string[])["Etc/GMT%2B12", "Pacific/Kiritimati"]) states.Add((await api.GetAsync<Food>($"foods/{egg.Id}?time_zone={zone}")).State);
        Assert.Equal(2, states.Count);
    }

    [Fact]
    public async Task Deleting_the_food_it_reacted_to_doesnt_forget_the_reaction()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var egg = await FoodAsync(api, "Egg", allergen: true);
        var omelette = await FoodAsync(api, "Omelette", from: egg.Id);
        await GivenAsync(app, omelette.Id, 30);
        await ReactedAsync(app, omelette.Id);
        await api.SendAsync<DeleteFoodResponse>(HttpMethod.Delete, $"foods/{omelette.Id}");
        var only = Assert.Single((await api.GetAsync<ListAllergensResponse>("allergens")).Allergens);
        Assert.Equal((FoodState.Reacted, "Egg"), (only.State, string.Join(',', only.Foods.Select(f => f.Name))));
    }
}
