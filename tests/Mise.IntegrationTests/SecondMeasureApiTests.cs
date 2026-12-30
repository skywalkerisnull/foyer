using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Mise.IntegrationTests;

/// <summary>A line's second amount and the amounts in the steps, through the API (ADR-0010).</summary>
[Collection(MiseCollection.Third)]
public class SecondMeasureApiTests(MiseFixture fixture)
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static async Task<JsonNode> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static string Text(JsonNode? node, string name) => node?[name]?.GetValue<string>() ?? "";

    private static object Yeast(double? quantity = 1.5, double? second = 0.5, string secondUnit = "tsp") =>
        new { quantity, unit = quantity is null ? "" : "g", secondQuantity = second, secondUnit, name = "dry yeast" };

    private static object Loaf(string title, object yeast, string step = "Dissolve the {yeast}.") => new
    {
        title, servings = 2, ingredients = new[] { yeast, new { name = "salt" } },
        method = new object[] { new { text = step, timing = new { kind = "STEP_TIMING_KIND_FIXED", minutes = 5 } }, new { text = "Bake." } },
    };

    private static string Title() => $"Loaf {Guid.NewGuid():N}"[..14];

    [Fact]
    public async Task Both_amounts_are_kept_and_scale_and_steps_say_them()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var id = Text(await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", Loaf(Title(), Yeast()), Ct)), "id");

        var recipe = await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{id}", Ct));
        Assert.Equal((0.5, "tsp"), (recipe["ingredients"]![0]!["secondQuantity"]!.GetValue<double>(), Text(recipe["ingredients"]![0], "secondUnit")));
        Assert.Null(recipe["ingredients"]![1]!["secondQuantity"]);
        Assert.Equal(("Dissolve the {yeast}.", "Dissolve the 1½ g (½ tsp) yeast."), (Text(recipe["method"]![0], "text"), Text(recipe["method"]![0], "shownText")));
        Assert.Equal("Dissolve the 1½ g (½ tsp) yeast.", recipe["steps"]![0]!.GetValue<string>());

        var plan = await ReadAsync(await parent.GetAsync($"/mise/v1/recipes/{id}/cook-plan?servings=4", Ct));
        Assert.Equal((3, 1), (plan["ingredients"]![0]!["quantity"]!.GetValue<double>(), plan["ingredients"]![0]!["secondQuantity"]!.GetValue<double>()));
        Assert.Equal("Dissolve the 3 g (1 tsp) yeast.", Text(plan["steps"]![0], "text"));
    }

    [Fact]
    public async Task A_client_that_knows_only_steps_gives_them_back_without_undoing_anything()
    {
        var parent = await fixture.ApiClientAsync("parent");
        var made = await ReadAsync(await parent.PostAsJsonAsync("/mise/v1/recipes", Loaf(Title(), Yeast()), Ct));

        var body = new { title = Text(made, "title"), servings = 2, ingredients = made["ingredients"], steps = made["steps"] };
        var saved = await ReadAsync(await parent.PutAsJsonAsync($"/mise/v1/recipes/{Text(made, "id")}", body, Ct));

        Assert.Equal("Dissolve the {yeast}.", Text(saved["method"]![0], "text"));
        Assert.Equal(5, saved["method"]![0]!["timing"]!["minutes"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(null, 0.5, "tsp", "Bake", "ingredients")]
    [InlineData(1.5, 0.0, "tsp", "Bake", "ingredients")]
    [InlineData(1.5, 0.5, "", "Bake", "ingredients")]
    [InlineData(1.5, null, "tsp", "Bake", "ingredients")]
    [InlineData(1.5, 0.5, "tsp", "Add the {flour}", "method")]
    [InlineData(1.5, 0.5, "tsp", "Add the {yeast", "method")]
    public async Task What_makes_no_sense_is_refused_by_field(double? quantity, double? second, string unit, string step, string field)
    {
        var parent = await fixture.ApiClientAsync("parent");

        var response = await parent.PostAsJsonAsync("/mise/v1/recipes", Loaf(Title(), Yeast(quantity, second, unit), step), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"field\":\"{field}\"", (await response.Content.ReadAsStringAsync(Ct)).Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }
}
