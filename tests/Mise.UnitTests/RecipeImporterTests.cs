using Mise.Server.Recipes;

namespace Mise.UnitTests;

public class RecipeImporterTests
{
    private const string GraphPage = """
        <html><head>
        <script type="application/ld+json">{"@context":"https://schema.org","@type":"WebSite","name":"Food Blog"}</script>
        <script type="application/ld+json">
        {"@context":"https://schema.org","@graph":[
          {"@type":"Organization","name":"Food Blog"},
          {"@type":["Recipe","NewsArticle"],
           "name":"Lamb &amp; Rosemary Pie",
           "description":"<p>A <b>hearty</b> pie.</p>",
           "recipeYield":["6","6 servings"],
           "prepTime":"PT20M","cookTime":"PT1H15M",
           "keywords":"pie, Winter, lamb",
           "recipeCategory":"Dinner",
           "recipeIngredient":["500g lamb mince","1 onion, diced","2 sprigs rosemary"],
           "recipeInstructions":[
             {"@type":"HowToSection","name":"Filling","itemListElement":[
               {"@type":"HowToStep","text":"Brown the lamb."},
               {"@type":"HowToStep","text":"Add the onion."}]},
             {"@type":"HowToStep","text":"Bake for an hour."}]}
        ]}
        </script></head><body></body></html>
        """;

    [Fact]
    public void Reads_a_recipe_nested_in_a_graph()
    {
        var r = RecipeImporter.ExtractFromHtml(GraphPage, 4, 20);

        Assert.NotNull(r);
        Assert.Equal("Lamb & Rosemary Pie", r.Title);
        Assert.Equal("A hearty pie.", r.Description);
        Assert.Equal(6, r.Servings);
        Assert.Equal(20, r.PrepMinutes);
        Assert.Equal(75, r.CookMinutes);
        Assert.Equal(["lamb mince", "onion", "rosemary"], r.Ingredients.Select(i => i.Name));
        Assert.Equal(500, r.Ingredients[0].Quantity, 3);
        Assert.Equal("g", r.Ingredients[0].Unit);
        Assert.Equal(["Brown the lamb.", "Add the onion.", "Bake for an hour."], r.Steps);
        Assert.Equal(["pie", "winter", "lamb", "dinner"], r.Tags);
    }

    [Fact]
    public void Fractions_written_with_a_fraction_slash_or_an_entity_go_into_the_quantity()
    {
        const string page = """
            <script type="application/ld+json">
            {"@type":"Recipe","name":"Biscuits","recipeIngredient":["1\u20444 cup white sugar","1 1&frasl;4 cups plain flour","&frac12; tsp salt"]}
            </script>
            """;

        var r = RecipeImporter.ExtractFromHtml(page, 4, 20);

        Assert.NotNull(r);
        Assert.Equal(["white sugar", "plain flour", "salt"], r.Ingredients.Select(i => i.Name));
        Assert.Equal([0.25, 1.25, 0.5], r.Ingredients.Select(i => Math.Round(i.Quantity, 3)));
        Assert.Equal(["cup", "cup", "tsp"], r.Ingredients.Select(i => i.Unit));
    }

    [Fact]
    public void Instructions_as_one_block_of_text_are_split_into_steps()
    {
        const string page = """
            <script type="application/ld+json">
            {"@type":"Recipe","name":"Toast","recipeYield":2,"recipeInstructions":"Toast the bread.\nButter it."}
            </script>
            """;

        var r = RecipeImporter.ExtractFromHtml(page, 4, 20);

        Assert.NotNull(r);
        Assert.Equal(2, r.Servings);
        Assert.Equal(["Toast the bread.", "Butter it."], r.Steps);
    }

    [Fact]
    public void Both_amounts_are_read_and_curly_brackets_in_a_step_are_only_punctuation()
    {
        var page = GraphPage.Replace("500g lamb mince", "500g flour (4 cups)", StringComparison.Ordinal).Replace("Brown the lamb.", "Brown {well} the lamb.", StringComparison.Ordinal);

        var r = RecipeImporter.ExtractFromHtml(page, 4, 20)!;

        Assert.Equal(("flour", 4, "cup"), (r.Ingredients[0].Name, r.Ingredients[0].SecondQuantity, r.Ingredients[0].SecondUnit));
        Assert.Equal("Brown (well) the lamb.", r.Steps[0]);
        Assert.Empty(RecipeValidator.Validate(r));
    }

    [Fact]
    public void A_page_without_a_recipe_yields_nothing()
    {
        Assert.Null(RecipeImporter.ExtractFromHtml("<html><script type=\"application/ld+json\">{not json</script></html>", 4, 20));
        Assert.Null(RecipeImporter.ExtractFromHtml("<html><body>Hello</body></html>", 4, 20));
    }

    [Fact]
    public void Missing_yield_defaults_to_four()
    {
        var r = RecipeImporter.ExtractFromHtml("""<script type="application/ld+json">{"@type":"Recipe","name":"Soup"}</script>""", 4, 20);

        Assert.Equal(4, r!.Servings);
    }
}
