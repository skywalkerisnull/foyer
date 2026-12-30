using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Recipes;

namespace Mise.UnitTests;

/// <summary>A step's appliance and temperature, stored and read back.</summary>
public class RecipeMappingTests
{
    private static Recipe Recipe(params RecipeStep[] steps)
    {
        var r = new Recipe { Title = "Wedges", Servings = 4 };
        r.Method.AddRange(steps);
        return r;
    }

    [Fact]
    public void A_steps_appliance_and_temperature_round_trip()
    {
        var e = new RecipeEntity { Title = "" };
        e.Apply(Recipe(
            new RecipeStep { Text = "Bake", Appliance = Appliance.Oven, Celsius = 200 },
            new RecipeStep { Text = "Crisp", Appliance = Appliance.AirFryer },
            new RecipeStep { Text = "Serve" }));

        Assert.Equal([(1, 200), (2, 0), (0, 0)], e.Steps.Select(s => ((int)s.Appliance, s.Celsius)));
        Assert.Equal([(Appliance.Oven, 200), (Appliance.AirFryer, 0), (Appliance.Unspecified, 0)],
            e.ToContract().Method.Select(s => (s.Appliance, s.Celsius)));
    }

    [Fact]
    public void A_steps_only_client_keeps_what_an_unchanged_step_cooks_in()
    {
        var e = new RecipeEntity { Title = "" };
        e.Apply(Recipe(new RecipeStep { Text = "Bake", Appliance = Appliance.Oven, Celsius = 200 }, new RecipeStep { Text = "Serve" }));
        var previous = e.Steps.ToList();

        var stepsOnly = new Recipe { Title = "Wedges", Servings = 4 };
        stepsOnly.Steps.AddRange(["Bake", "Serve hot"]);
        e.Apply(stepsOnly, previous);

        Assert.Equal([(1, 200), (0, 0)], e.Steps.Select(s => ((int)s.Appliance, s.Celsius)));
    }

    [Fact]
    public void Both_amounts_and_a_steps_names_are_stored_as_given_and_the_mirror_reads_them_out()
    {
        var recipe = Recipe(new RecipeStep { Text = "Whisk in the {flour}." });
        recipe.Ingredients.AddRange(IngredientParser.ParseLines(["500 g flour (4 cups)", "2 eggs"]));
        var e = new RecipeEntity { Title = "" };
        e.Apply(recipe);

        Assert.Equal([(4m, "cup"), (null, "")], e.Ingredients.Select(i => (i.SecondQuantity, i.SecondUnit)));
        var back = e.ToContract();
        Assert.Equal(recipe.Ingredients, back.Ingredients);
        Assert.Equal(("Whisk in the {flour}.", "Whisk in the 500 g (4 cups) flour."), (back.Method[0].Text, back.Method[0].ShownText));
        Assert.Equal(["Whisk in the 500 g (4 cups) flour."], back.Steps);
    }

    [Fact]
    public void What_a_phone_keeps_never_shows_brackets_even_to_the_scripts_from_before()
    {
        var recipe = Recipe(new RecipeStep { Text = "Whisk in the {flour}." }, new RecipeStep { Text = "Bake." });
        recipe.Ingredients.Add(IngredientParser.Parse("500 g flour (4 cups)"));

        var steps = Mise.Server.Web.OfflineEndpoints.ToKeep(recipe)["method"]!.AsArray();

        Assert.Equal(["Whisk in the flour.", "Bake."], steps.Select(s => s!["text"]!.GetValue<string>()));
        Assert.Equal("Whisk in the {flour}.", steps[0]!["written"]!.GetValue<string>());
        Assert.Null(steps[1]!["written"]);
    }
}
