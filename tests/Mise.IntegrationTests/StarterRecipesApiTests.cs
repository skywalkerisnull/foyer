using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Mise.IntegrationTests;

/// <summary>The recipes that come with Mise, and making them the household's own.</summary>
[Collection(MiseCollection.Second)]
public class StarterRecipesApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task Theyre_added_once_with_their_meal_and_products_and_the_households_own_product_stays()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var child = await fixture.ApiClientAsync("child");
        async Task<List<JsonNode>> StartersAsync() => [.. (await ReadAsync(await parent.GetAsync("/mise/v1/starter-recipes", Ct)))["starters"]!.AsArray().Select(s => s!)];
        Task<HttpResponseMessage> AddAsync(HttpClient who, params string[] ids) => who.PostAsJsonAsync("/mise/v1/starter-recipes:add", new { starterIds = ids }, Ct);

        var starters = await StartersAsync();
        Assert.True(starters.Count >= 10);
        Assert.All(starters, s => Assert.False(s["added"]?.GetValue<bool>() ?? false));
        Assert.Equal("EQUIPMENT_ICE_CREAM_MAKER", starters[0]["recipe"]!["shownEquipment"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.Forbidden, (await AddAsync(child, "roasted-bread")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(parent)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(parent, "no-such-thing")).StatusCode);

        // The household has its own broccolini and its own idea of semolina.
        await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/product-links", new { ingredient = "semolina", url = "https://www.coles.com.au/product/our-semolina-500g-7700001" }, Ct));
        var pizza = await ReadAsync(await AddAsync(parent, "slow-ferment-pizza-dough"));
        Assert.Single(pizza["recipes"]!.AsArray());
        Assert.Empty(pizza["mealsAdded"]!.AsArray());
        var links = (await ReadAsync(await parent.GetAsync("/mise/v1/product-links", Ct)))["links"]!.AsArray().Select(l => (Ingredient: l!["ingredient"]!.GetValue<string>(), Code: l["stockcode"]?.GetValue<string>())).ToList();
        Assert.Equal("7700001", Assert.Single(links, l => l.Ingredient == "semolina").Code);
        Assert.Single(links, l => l.Ingredient == "00 flour");

        // The roast dinner's dishes, a few at a time: the saved meal comes with the last of them.
        var first = await ReadAsync(await AddAsync(parent, "rib-eye-roast", "peppercorn-sauce", "roast-vegetables"));
        Assert.Empty(first["mealsAdded"]!.AsArray());
        var rest = await ReadAsync(await AddAsync(parent, "rib-eye-roast", "mashed-potatoes", "roasted-bread"));
        Assert.Equal(2, rest["recipes"]!.AsArray().Count); // the roast was already here
        Assert.Equal("Rib eye roast dinner", Assert.Single(rest["mealsAdded"]!.AsArray())!.GetValue<string>());
        Assert.Equal(5, (await StartersAsync()).Count(s => s["added"]?.GetValue<bool>() ?? false) - 1);

        // Each cooks: planned from its own servings, waits and guide.
        foreach (var starter in (await StartersAsync()).Where(s => s["added"]?.GetValue<bool>() ?? false))
        {
            var title = starter["recipe"]!["title"]!.GetValue<string>();
            var id = (await ReadAsync(await parent.GetAsync($"/mise/v1/recipes?query={Uri.EscapeDataString(title)}", Ct)))["recipes"]!.AsArray().First(r => r!["title"]!.GetValue<string>() == title)!["id"]!.GetValue<string>();
            var plan = await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{id}/cook-plan?servings=6&weightGrams=1500", Ct));
            Assert.NotEmpty(plan["steps"]!.AsArray());
        }
    }
}
