using System.Net;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using FirstFood = Feeding.Contracts.V1.FirstFood;
using Food = Feeding.Contracts.V1.Food;
using FoodTier = Feeding.Contracts.V1.FoodTier;

namespace Feeding.Module.Tests.Api;

/// <summary>The foods a new home is offered to start from.</summary>
public class FirstFoodsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<FirstFood>> OfferedAsync(HttpClient api) => (await api.GetAsync<ListFirstFoodsResponse>("first-foods")).Foods;
    private static Task<AddFirstFoodsResponse> AddAsync(HttpClient api, params IEnumerable<string> names) => api.PostAsync<AddFirstFoodsResponse>("first-foods:add", new AddFirstFoodsRequest { Names = { names } });

    [Fact]
    public async Task An_empty_list_gets_what_was_chosen_and_no_medicine()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var offered = await OfferedAsync(api);
        Assert.Equal(67, offered.Count);
        Assert.All(offered, f => Assert.True(f.Kind.Length > 0 && f.Here.Length == 0 && !f.Reacted));
        Assert.Empty((await api.GetAsync<ListFoodsResponse>("foods")).Foods); // Looking adds nothing.

        Assert.Equal(["Pear", "Egg"], (await AddAsync(api, "Pear", "Egg")).Added);
        var foods = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.ToDictionary(f => f.Name);
        Assert.Equal(["Egg", "Pear"], foods.Keys.Order());
        Assert.Equal((true, false, 7), (foods["Egg"].Allergen, foods["Egg"].HasEveryDays, foods["Egg"].UsualEveryDays));
        Assert.Equal((false, false, FoodTier.Ingredient), (foods["Pear"].Allergen, foods["Pear"].HasUsualEveryDays, foods["Pear"].Tier));

        Assert.Equal(65, (await AddAsync(api, offered.Select(f => f.Name))).Added.Count);
        foods = (await api.GetAsync<ListFoodsResponse>("foods")).Foods.ToDictionary(f => f.Name);
        Assert.Equal(67, foods.Count);
        // Tofu is soy, so a reaction to one is known for the other.
        Assert.Equal([foods["Soy"].Id], foods["Tofu"].MadeFrom);
        Assert.Empty((await AddAsync(api, offered.Select(f => f.Name))).Added);
        Assert.Empty((await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines);
    }

    /// <summary>Tofu is soy. Without soy on the list to say so for it, it says so itself.</summary>
    [Fact]
    public async Task Tofu_is_an_allergen_with_soy_on_the_list_or_without()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Equal((true, "Soy"), (await OfferedAsync(api)).Where(f => f.Name == "Tofu").Select(f => (f.Allergen, f.MadeFrom)).Single());
        await AddAsync(api, "Tofu");
        var alone = Assert.Single((await api.GetAsync<ListFoodsResponse>("foods")).Foods);
        Assert.Equal((true, 0, 7), (alone.Allergen, alone.MadeFrom.Count, alone.UsualEveryDays));
        Assert.Equal(["Tofu"], (await api.GetAsync<ListAllergensResponse>("allergens")).Allergens.Select(a => a.Name));

        // Taken off, soy says nothing for it either.
        await using var other = await FeedingApp.StartAsync(containers);
        using var theirs = await other.ApiAsync();
        var soy = await theirs.FoodAsync("Soy", allergen: true);
        using (await theirs.DeleteAsync($"/feeding/v1/foods/{soy.Id}", Ct)) { }
        await AddAsync(theirs, "Tofu");
        Assert.True(Assert.Single((await theirs.GetAsync<ListFoodsResponse>("foods")).Foods).Allergen);
    }

    [Fact]
    public async Task What_the_home_has_is_left_as_it_is()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var eggs = await api.PostAsync<Food>("foods", new Food { Name = "Eggs", Tier = FoodTier.Ingredient, EveryDays = 3, ClientId = Rest.NewId() });
        var pear = await api.PostAsync<Food>("foods", new Food { Name = "Pear", Tier = FoodTier.Ingredient, EveryDays = 0, ClientId = Rest.NewId() });
        var fig = await api.FoodAsync("Fig");
        using (await api.DeleteAsync($"/feeding/v1/foods/{fig.Id}", Ct)) { }
        // Two of a name, as the app this came from allowed.
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<FeedingContext>>().CreateDbContextAsync(Ct))
        {
            db.SolidFoods.AddRange(new() { Name = "Rice", DefaultFrequencyDays = 5 }, new() { Name = "Rice" });
            await db.SaveChangesAsync(Ct);
        }

        var offered = (await OfferedAsync(api)).ToDictionary(f => f.Name);
        Assert.Equal(("Eggs", "Pear", "Rice", ""), (offered["Egg"].Here, offered["Pear"].Here, offered["Rice"].Here, offered["Oats"].Here));
        Assert.Equal(["Fig"], offered.Values.Where(f => f.Deleted).Select(f => f.Name));
        var added = (await AddAsync(api, offered.Keys)).Added;
        Assert.DoesNotContain("Egg", added);
        Assert.DoesNotContain("Rice", added);
        Assert.DoesNotContain("Fig", added); // Somebody took it off.
        Assert.Equal(63, added.Count);
        Assert.Equal(eggs, await api.GetAsync<Food>($"foods/{eggs.Id}"));
        Assert.Equal(pear, await api.GetAsync<Food>($"foods/{pear.Id}"));
    }

    [Fact]
    public async Task One_with_something_reacted_to_in_its_name_is_left_for_them_to_add()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        var potato = await api.FoodAsync("Potato");
        await FoodsTests.ReactedAsync(app, potato.Id);
        Assert.Equal(["Sweet Potato"], (await OfferedAsync(api)).Where(f => f.Reacted).Select(f => f.Name));
        Assert.Equal(["Carrot"], (await AddAsync(api, "Sweet Potato", "Potato", "Carrot")).Added);
    }

    [Fact]
    public async Task Only_those_offered_can_be_added()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var api = await app.ApiAsync();
        Assert.Contains("names", (await api.RefusedAsync(HttpMethod.Post, "first-foods:add", new AddFirstFoodsRequest())).Keys);
        Assert.Contains("names", (await api.RefusedAsync(HttpMethod.Post, "first-foods:add", new AddFirstFoodsRequest { Names = { "Pear", "Honey" } })).Keys);
        Assert.Empty((await api.GetAsync<ListFoodsResponse>("foods")).Foods);
    }

    [Theory]
    [InlineData("Eggs", "Egg"), InlineData("Tomatoes", "Tomato"), InlineData("blueberries", "Blueberry"), InlineData("Peaches", "Peach"), InlineData("Milk", "Cow's Milk"), InlineData("Cows’ milk", "Cow's Milk")]
    [InlineData("Courgette", "Zucchini"), InlineData("Sesame seeds", "Sesame"), InlineData("Rolled oats", null), InlineData("Eggplant", "Eggplant"), InlineData("Oat", "Oats"), InlineData("Greek yoghurt", null)]
    public void A_food_is_known_by_its_other_names(string theirs, string? first) => Assert.Equal(first, FirstFoods.All.SingleOrDefault(f => f.Is(theirs))?.Name);
}
