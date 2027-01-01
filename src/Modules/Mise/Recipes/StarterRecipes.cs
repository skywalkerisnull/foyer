using System.Text.Json;
using System.Text.Json.Serialization;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Recipes;

/// <summary>A product a starter recipe's ingredient is bought as.</summary>
public sealed record StarterProduct(string Ingredient, string Stockcode, string Name, decimal PackQuantity, string PackUnit, string Url);

/// <summary>
/// The recipes that come with Mise (<c>starter-recipes.json</c>): a few that between them show what a recipe can do. Its ingredient lines are written as
/// in the ingredients box and read by <see cref="IngredientParser"/>, so what's added is just what typing it in would have given.
/// </summary>
public sealed class StarterRecipes
{
    public static StarterRecipes Default { get; } = Load();

    public IReadOnlyList<StarterRecipe> Recipes { get; }
    public IReadOnlyList<StarterMeal> Meals { get; }
    public IReadOnlyList<StarterProduct> Products { get; }

    private StarterRecipes(Data data)
    {
        Recipes = [.. data.Recipes.Select(r => new StarterRecipe { StarterId = r.Id, Shows = r.Shows, Recipe = ToRecipe(r) })];
        Meals = [.. data.Meals.Select(m => new StarterMeal { Name = m.Name, StarterIds = { m.Dishes } })];
        Products = data.Products;
    }

    private static Recipe ToRecipe(Row r)
    {
        var recipe = new Recipe
        {
            Title = r.Title, Description = r.Description, Servings = r.Servings, PrepMinutes = r.Prep, CookMinutes = r.Cook, Course = r.Course, Batchable = r.Batchable,
            MakesQuantity = r.Makes, MakesUnit = r.MakesUnit, Amounts = r.Amounts, RoastProfileId = r.Roast, Bases = r.Bases, BaseMm = r.BaseMm,
        };
        recipe.Tags.AddRange(r.Tags);
        recipe.Ingredients.AddRange(IngredientParser.ParseLines(r.Ingredients));
        recipe.Method.AddRange(r.Steps.Select(s => new RecipeStep { Text = s.Text, Appliance = s.Appliance, Celsius = s.Celsius, Timing = ToTiming(s) }));
        return recipe;
    }

    private static StepTiming ToTiming(Step s) => s switch
    {
        { Wait: > 0 } => new StepTiming
        {
            Kind = StepTimingKind.LongWait, WaitMinutes = s.Wait, ShortestMinutes = s.Shortest, LongestMinutes = s.Longest, WaitPlace = s.Place, PartName = s.Part,
        },
        { Roast: not RoastStage.Unspecified } => new StepTiming { Kind = StepTimingKind.RoastGuide, RoastStage = s.Roast },
        { Minutes: > 0 } => new StepTiming { Kind = StepTimingKind.Fixed, Minutes = s.Minutes },
        _ => new StepTiming { Kind = StepTimingKind.None },
    };

    private static StarterRecipes Load()
    {
        using var stream = typeof(StarterRecipes).Assembly.GetManifestResourceStream("Mise.Server.Recipes.starter-recipes.json")
            ?? throw new InvalidOperationException("starter-recipes.json isn't embedded.");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() }, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        return new StarterRecipes(JsonSerializer.Deserialize<Data>(stream, options) ?? throw new InvalidOperationException("starter-recipes.json is empty."));
    }

    private sealed record Data(StarterProduct[] Products, Row[] Recipes, Meal[] Meals);

    private sealed record Meal(string Name, string[] Dishes);

    private sealed record Row(string Id, string Title, string Shows, int Servings, int Prep, int Cook, string[] Tags, string Description, string[] Ingredients, Step[] Steps,
        Course Course = Course.Unspecified, double Makes = 0, string MakesUnit = "", RecipeAmounts Amounts = RecipeAmounts.Unspecified, string Roast = "", bool Batchable = false, int Bases = 0, int BaseMm = 0);

    private sealed record Step(string Text, int Minutes = 0, int Wait = 0, int Shortest = 0, int Longest = 0, WaitPlace Place = WaitPlace.Unspecified, string Part = "",
        RoastStage Roast = RoastStage.Unspecified, Appliance Appliance = Appliance.Unspecified, int Celsius = 0);
}
