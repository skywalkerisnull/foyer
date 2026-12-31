using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Mise.IntegrationTests;

/// <summary>A recipe's <c>sides_offer</c>, and the egg whites or yolks a cook plan says are left over.</summary>
[Collection(MiseCollection.Second)]
public class SidesAndLeftoversApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static bool Offers(JsonNode recipe) => recipe["offersSides"]?.GetValue<bool>() ?? false;

    private static async Task<JsonNode> RecipeAsync(HttpClient parent, string title, string ingredient, int quantity, object? extra = null) =>
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title = $"{title} {Guid.NewGuid():N}", servings = 4, course = "COURSE_DESSERT",
            ingredients = new[] { extra ?? new { name = "sugar", quantity = 90.0, unit = "g" }, new { name = ingredient, quantity, unit = "" } },
            method = new object[] { new { text = "Whisk." } },
        }, Ct));

    [Fact]
    public async Task A_recipe_offers_sides_by_its_course_until_it_says_otherwise()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var made = await RecipeAsync(parent, "Gelato", "egg yolks", 6);
        var id = made["id"]!.GetValue<string>();
        Assert.False(Offers(made));

        async Task<HttpResponseMessage> PutAsync(string course, string offer) =>
            await parent.PutAsJsonAsync($"/mise/v1/recipes/{id}", new { id, title = made["title"]!.GetValue<string>(), servings = 4, course, sidesOffer = offer }, Ct);
        Assert.True(Offers(await ReadAsync(await PutAsync("COURSE_DESSERT", "SIDES_OFFER_YES"))));
        Assert.True(Offers(await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{id}", Ct))));
        Assert.False(Offers(await ReadAsync(await PutAsync("COURSE_MAIN", "SIDES_OFFER_NO"))));
        Assert.True(Offers(await ReadAsync(await PutAsync("COURSE_MAIN", "SIDES_OFFER_UNSPECIFIED"))));
        var refused = await parent.PutAsJsonAsync($"/mise/v1/recipes/{id}", new { id, title = "x", servings = 4, sidesOffer = 9 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task Yolks_leave_whites_scaled_to_the_cook_with_the_recipes_that_use_them()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var gelato = (await RecipeAsync(parent, "Gelato", "Large egg yolks", 6))["id"]!.GetValue<string>();
        // As near to all twelve as can be, so it's among the few offered whatever else the shared database holds.
        var meringue = (await RecipeAsync(parent, "Meringue", "egg whites", 12))["id"]!.GetValue<string>();
        // Whites that are only offered in a pick group aren't used as written.
        var maybe = (await RecipeAsync(parent, "Maybe", "sugar", 1, new { name = "egg whites", quantity = 12.0, unit = "", pickGroup = "Top", pickedByDefault = false }))["id"]!.GetValue<string>();

        var plan = await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{gelato}/cook-plan?servings=8", Ct));
        var left = Assert.Single(plan["leftovers"]!.AsArray())!;
        Assert.Equal("egg white", left["name"]!.GetValue<string>());
        Assert.Equal(12, left["count"]!.GetValue<int>());
        var uses = left["uses"]!.AsArray();
        Assert.Equal(12, Assert.Single(uses, u => u!["recipeId"]!.GetValue<string>() == meringue)!["needs"]!.GetValue<int>());
        Assert.DoesNotContain(uses, u => u!["recipeId"]!.GetValue<string>() == gelato || u["recipeId"]!.GetValue<string>() == maybe);

        // Cooked together, the whites go in: nothing's left.
        var both = await ReadAsync(await parent.PostAsJsonAsync($"/mise/v1/recipes/{gelato}/cook-plan", new { servings = 8, extraDishes = new[] { new { recipeId = meringue, servings = 4 } } }, Ct));
        Assert.Empty(both["leftovers"]?.AsArray() ?? []);
    }

    [Fact]
    public async Task A_planned_meal_of_a_recipe_made_in_batches_is_bought_and_cooked_whole()
    {
        var parent = await fixture.ApiClientAsync("parent");
        async Task<string> MakeAsync(string amounts, double makes, int serves = 40) => (await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", new
        {
            title = $"Tubs {Guid.NewGuid():N}", servings = serves, amounts, makesQuantity = makes, makesUnit = makes > 0 ? "tubs" : "",
            ingredients = new[] { new { name = $"cream{Guid.NewGuid():N}", quantity = 40.0, unit = "ml" } }, method = new object[] { new { text = "Churn." } },
        }, Ct)))["id"]!.GetValue<string>();
        async Task<JsonNode> PlanAsync(string recipeId, string date) =>
            await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/meal-entries", new { date, slot = "MEAL_SLOT_SUPPER", recipeId, status = "MEAL_ENTRY_STATUS_PLANNED" }, Ct));

        // One batch serves as many as anything is cooked for, so it's one however many people the other tests have added.
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/people", new { name = $"Eve{Guid.NewGuid():N}", role = "HOUSEHOLD_ROLE_PARENT", portion = 1.0 }, Ct));
        var whole = await PlanAsync(await MakeAsync("RECIPE_AMOUNTS_UNSPECIFIED", 2, serves: 100), "2031-03-04");
        Assert.Equal(100, whole["servings"]!.GetValue<int>());
        Assert.False(whole["servingsFixed"]?.GetValue<bool>() ?? false);
        // For who's eating it's the same whatever the recipe serves. How many they are depends on what other tests have added, so 40 is possible.
        var eaters = await PlanAsync(await MakeAsync("RECIPE_AMOUNTS_EATERS", 2), "2031-03-05");
        var others = await PlanAsync(await MakeAsync("RECIPE_AMOUNTS_EATERS", 2, serves: 90), "2031-03-06");
        Assert.Equal(eaters["servings"]!.GetValue<int>(), others["servings"]!.GetValue<int>());
    }
}
