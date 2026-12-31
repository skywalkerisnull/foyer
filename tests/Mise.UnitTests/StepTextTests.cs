using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.UnitTests;

/// <summary>Amounts in a step's words: "Dissolve the {yeast}." (ADR-0010).</summary>
public class StepTextTests
{
    private static readonly IReadOnlyList<Ingredient> Bread = IngredientParser.ParseLines(
        ["500 g bread flour (4 cups)", "1.5 g dry yeast (½ tsp)", "100 g butter", "20 g butter, melted", "salt", "3 eggs", "1 cup caster sugar", "2 tbsp brown sugar"]);

    [Theory]
    [InlineData("Dissolve the {yeast}.", "Dissolve the 3 g (1 tsp) yeast.")]
    [InlineData("Dissolve the { Dry Yeast }.", "Dissolve the 3 g (1 tsp) Dry Yeast.")]
    [InlineData("Rub {butter} into {bread flour}", "Rub 200 g butter into 1 kg (8 cups) bread flour")]
    [InlineData("Brush with {butter, melted}.", "Brush with 40 g butter.")]
    [InlineData("Beat in {egg}, then {salt}", "Beat in 6 egg, then salt")]
    [InlineData("Nothing to see: 2 cups", "Nothing to see: 2 cups")]
    [InlineData("Fold in {walnuts}", "Fold in walnuts")] // not in the recipe any more
    [InlineData("Add {sugar}", "Add sugar")] // could be either
    [InlineData("Stray } and { and {}", "Stray  and  and ")]
    public void A_name_in_brackets_is_read_with_its_amount(string written, string read) => Assert.Equal(read, StepText.Show(written, Bread, 2));

    [Theory]
    [InlineData("Dissolve the {yeast} in {butter}", null)]
    [InlineData("Add {salt}", null)]
    [InlineData("Add 2 cups", null)]
    [InlineData("Fold in {walnuts}", "“{walnuts}” isn't one of the ingredients. Write it as the ingredients do, or take off the { and }.")]
    [InlineData("Add {sugar}", "“{sugar}” could be {caster sugar} or {brown sugar}. Write the one you mean.")]
    [InlineData("Add {}", "write an ingredient's name between the { and }, like {flour}.")]
    [InlineData("Add {yeast", "there's a { or } on its own. Write an ingredient as {flour}, or take it out.")]
    public void Saving_says_what_a_name_cannot_be(string written, string? problem) => Assert.Equal(problem, StepText.Problem(written, Bread));

    [Fact]
    public void A_dough_says_how_big_and_how_many_and_an_ingredient_of_that_name_keeps_it()
    {
        Assert.Equal("Divide into 6, each 30 cm", StepText.Show("Divide into { Count }, each {size}", Bread, 1, size: "30 cm", count: 6));
        Assert.Equal("Divide into count", StepText.Show("Divide into {count}", Bread));
        Assert.Null(StepText.Problem("Divide into {count}", Bread, sized: true));
        Assert.Equal("“{count}” is how many pizzas are made: say what bases the recipe makes, under Advanced, to write it.", StepText.Problem("Divide into {count}", Bread));

        var odd = IngredientParser.ParseLines(["2 cups count", "3 cups size", "4 large count eggs"]);
        Assert.Equal("Add 2 cups count and 3 cups size", StepText.Show("Add {count} and {size}", odd, 1, size: "30 cm", count: 6));
        Assert.Equal("Divide into 6", StepText.Show("Divide into {count}", [.. odd.Skip(2)], 1, size: "30 cm", count: 6)); // only part of a name
        Assert.Null(StepText.Problem("Add {count}", odd));
    }

    [Fact]
    public void Two_lines_exactly_alike_need_a_note()
    {
        var lines = IngredientParser.ParseLines(["100 g butter", "50 g butter"]);

        Assert.Contains("more than once", StepText.Problem("Melt {butter}", lines), StringComparison.Ordinal);
        Assert.Equal("Melt butter", StepText.Show("Melt {butter}", lines));
        Assert.Null(StepText.NameOf(lines[0], lines));
    }

    [Fact]
    public void One_thing_or_another_is_whichever_is_used_and_what_is_not_picked_has_no_amount()
    {
        var lines = IngredientParser.ParseLines(["Pick one from Chicken:", "750 g chicken thighs", "? 600 g chicken breast", "", "Pick from Veg:", "500 g pumpkin", "? 2 carrots"]);
        var picks = new IngredientPicks { Names = { "chicken breast", "carrots" } };

        Assert.Equal("Brown 750 g chicken, add 500 g pumpkin and carrots", StepText.Show("Brown {chicken}, add {pumpkin} and {carrots}", lines));
        Assert.Equal("Brown 600 g chicken, add pumpkin and 2 carrots", StepText.Show("Brown {chicken}, add {pumpkin} and {carrots}", lines, picks: picks));
        Assert.Null(StepText.Problem("Brown {chicken}", lines));
    }

    [Theory]
    [InlineData("Stir in the yeast.", "dry yeast", "Stir in the {yeast}.")]
    [InlineData("Stir in the Dry Yeast.", "dry yeast", "Stir in the {Dry Yeast}.")]
    [InlineData("Rub 100 g butter into the flour", "butter", "Rub {butter} into the flour")]
    [InlineData("Add 500 g (4 cups) flour", "bread flour", "Add {flour}")]
    [InlineData("Add 4 cups of the flour", "bread flour", "Add {flour}")]
    [InlineData("Rub 50 g of the butter in", "butter", "Rub 50 g of the butter in {butter}")] // only some of it
    [InlineData("Brush with the butter", "butter, melted", "Brush with the {butter, melted}")]
    [InlineData("Add the sugar", "caster sugar", "Add the {caster sugar}")]
    [InlineData("Mix well", "dry yeast", "Mix well {dry yeast}")]
    [InlineData("", "dry yeast", "{dry yeast}")]
    [InlineData("Add {yeast} and more yeast", "dry yeast", "Add {yeast} and more {yeast}")]
    [InlineData("Mix", "walnuts", "Mix")]
    public void Putting_an_amount_in_goes_around_the_words_already_there(string text, string name, string after)
    {
        Assert.Equal(after, StepText.Insert(text, name, Bread));
        Assert.Null(StepText.Problem(after, Bread));
    }

    private static Recipe Loaf()
    {
        var recipe = new Recipe { Id = "loaf", Title = "Loaf", Servings = 2 };
        recipe.Ingredients.AddRange(Bread);
        recipe.Method.Add(new RecipeStep { Text = "Whisk {bread flour} and {yeast}.", Timing = new StepTiming { Kind = StepTimingKind.Fixed, Minutes = 5 } });
        recipe.Method.Add(new RecipeStep { Text = "Brush with {butter, melted}." });
        return recipe;
    }

    [Fact]
    public void A_cook_plan_has_the_amounts_for_its_servings_and_so_has_everything_that_reads_it()
    {
        var plan = CookPlanner.Plan(new CookPlanInput(Loaf(), null, 4, 0, Doneness.Unspecified, null, null, DateTimeOffset.UnixEpoch));

        Assert.Equal(["Whisk 1 kg (8 cups) bread flour and 3 g (1 tsp) yeast.", "Brush with 40 g butter."], plan.Steps.Select(s => s.Text));
        Assert.Equal([0, 1], plan.Steps[0].IngredientIndexes);
        Assert.Contains(CookPlanText.Rows(plan, null, TimeZoneInfo.Utc), r => r.Title == plan.Steps[0].Text);
        Assert.Equal("3 g · 1 tsp dry yeast", CookText.IngredientLine(plan.Ingredients[1]));
        Assert.DoesNotContain('{', KitchenTimersModel.Suggest(plan.Steps[0])!.Label);
    }

    [Fact]
    public void An_amounts_words_do_not_say_which_ingredients_a_step_uses()
    {
        var recipe = new Recipe { Servings = 1 };
        recipe.Ingredients.AddRange(IngredientParser.ParseLines(["2 cloves garlic", "3 cloves"]));
        recipe.Method.Add(new RecipeStep { Text = "Crush the {garlic}." });
        recipe.Method.Add(new RecipeStep { Text = "Add the cloves." });

        var plan = CookPlanner.Plan(new CookPlanInput(recipe, null, 0, 0, Doneness.Unspecified, null, null, DateTimeOffset.UnixEpoch));

        Assert.Equal("Crush the 2 cloves garlic.", plan.Steps[0].Text);
        Assert.Equal([0], plan.Steps[0].IngredientIndexes);
        Assert.Equal([1], plan.Steps[1].IngredientIndexes);
    }

    [Theory]
    [InlineData("Add 1.25 kg (10 cups) flour. Mix", "Add 1.25 kg (10 cups) flour")]
    [InlineData("Heat to 1.5. Stir", "Heat to 1.5")]
    public void A_steps_first_words_do_not_stop_inside_a_number(string text, string clause) => Assert.Equal(clause, CookText.Clause(text));

    [Fact]
    public void A_steps_only_client_giving_back_what_it_read_changes_nothing()
    {
        var stored = Loaf();
        foreach (var step in stored.Method) step.ShownText = StepText.Show(step.Text, stored.Ingredients);
        var back = new Recipe { Steps = { stored.Method[0].ShownText, "", "Bake it." } };

        back.WithSteps(stored);

        Assert.Equal([stored.Method[0].Text, "", "Bake it."], back.Steps);
    }
}
