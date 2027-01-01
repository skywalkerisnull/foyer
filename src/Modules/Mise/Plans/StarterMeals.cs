using System.Text.Json;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>A starter recipe as the household has it, or null for its id while it's only offered.</summary>
public sealed record StarterRecipeHere(Guid? Id, string Title, int Bases);

/// <summary>
/// The meals with parts that come with Mise (<c>starter-meals.json</c>, ADR-0017). Each amount is for one person, or for one of several, and its recipes are all
/// starters. Lines are written as in the ingredients box and read by <see cref="IngredientParser"/>. Pure.
/// </summary>
public sealed class StarterMeals
{
    public static StarterMeals Default { get; } = Load();

    private readonly IReadOnlyList<Row> rows;

    private StarterMeals(IReadOnlyList<Row> rows) => this.rows = rows;

    public IReadOnlyList<string> Ids => [.. rows.Select(r => r.Id)];
    public string Shows(string id) => Of(id).Shows;

    /// <summary>The starter recipes a meal's parts can be.</summary>
    public IReadOnlyList<string> RecipesOf(string id) => [.. Of(id).Parts.SelectMany(p => p.Choices).Where(c => c.Recipe.Length > 0).Select(c => c.Recipe).Distinct(StringComparer.Ordinal)];

    /// <summary>The meal, with each recipe as <paramref name="have"/> says it is here. A choice whose recipe isn't there can only be bought, or is left out.</summary>
    public SavedMeal Meal(string id, IReadOnlyDictionary<string, StarterRecipeHere> have)
    {
        var row = Of(id);
        var meal = new SavedMeal { Name = row.Name, OtherNames = { row.OtherNames ?? [] } };
        if (row.Several is { } several) meal.Several = new MealSeveral { Count = several.Count, Sized = several.SizeMm > 0, SizeMm = several.SizeMm, WrittenMm = several.SizeMm, Each = several.Each };
        foreach (var p in row.Parts)
        {
            var kind = Kind(p.Kind);
            var part = new SavedMealPart { Kind = kind, Word = p.Word, PickMany = p.Many, AtLeast = p.AtLeast, Required = p.Required, AtTable = p.AtTable, Shared = row.Several is not null && (p.Shared ?? PartKinds.Of(kind).Shared) };
            part.Choices.AddRange(p.Choices.Select(c => Choice(c, kind, row.Several?.SizeMm > 0, have)).OfType<SavedMealChoice>());
            // What's usual may be a recipe that isn't here: then the first there is.
            if (part.Choices.Count > 0 && p.Required && !part.Choices.Any(c => c.Usual)) part.Choices[0].Usual = true;
            if (part.Choices.Count > 0) meal.Parts.Add(part);
        }

        foreach (var kind in row.Kinds ?? [])
        {
            var pizza = new SavedPizza { Name = kind.Name, WrittenMm = row.Several?.SizeMm ?? 0 };
            foreach (var (part, lines) in new[] { (MealPartKind.Sauce, kind.Sauce), (MealPartKind.Topping, kind.Topping), (MealPartKind.Garnish, kind.Garnish) })
            {
                foreach (var text in lines ?? [])
                {
                    var line = IngredientParser.Parse(text);
                    // One of the meal's own choices comes as that is: made, if it's a recipe here.
                    var same = meal.Parts.FirstOrDefault(p => p.Kind == part)?.Choices.FirstOrDefault(c => ShoppingListBuilder.Key(c.Line.Name) == ShoppingListBuilder.Key(line.Name));
                    line.Meal = same?.Line.Meal?.Clone() ?? new MealLine();
                    line.Meal.Part = part;
                    pizza.Toppings.Add(line);
                }
            }

            meal.Kinds.Add(pizza);
        }

        return meal;
    }

    private static SavedMealChoice? Choice(ChoiceRow c, MealPartKind part, bool sized, IReadOnlyDictionary<string, StarterRecipeHere> have)
    {
        var recipe = c.Recipe.Length == 0 ? null : have.GetValueOrDefault(c.Recipe);
        // The household's own of that name may not be a dough that says what it makes.
        if (sized && part == MealPartKind.Base && recipe is { Bases: 0 }) recipe = null;
        if (c.Recipe.Length > 0 && recipe is null && !c.CanBuy) return null;
        var line = c.Line.Length > 0 ? IngredientParser.Parse(c.Line) : new Ingredient { Name = recipe!.Title };
        line.Meal = new MealLine { Part = part, RecipeId = recipe?.Id?.ToString() ?? "", Make = recipe is not null };
        return new SavedMealChoice { Line = line, Usual = c.Usual, CanBuy = c.CanBuy && recipe is not null };
    }

    private static MealPartKind Kind(string name) => Enum.Parse<MealPartKind>(name.Replace("-", "", StringComparison.Ordinal), ignoreCase: true);

    private Row Of(string id) => rows.First(r => r.Id == id);

    private static StarterMeals Load()
    {
        using var stream = typeof(StarterMeals).Assembly.GetManifestResourceStream("Mise.Server.Recipes.starter-meals.json") ?? throw new InvalidOperationException("starter-meals.json isn't embedded.");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
        return new StarterMeals((JsonSerializer.Deserialize<Data>(stream, options) ?? throw new InvalidOperationException("starter-meals.json is empty.")).Meals);
    }

    private sealed record Data(Row[] Meals);
    private sealed record Row(string Id, string Name, string Shows, PartRow[] Parts, string[]? OtherNames = null, SeveralRow? Several = null, KindRow[]? Kinds = null);
    private sealed record SeveralRow(int Count, int SizeMm = 0, string Each = "");
    private sealed record PartRow(string Kind, ChoiceRow[] Choices, string Word = "", bool Many = false, int AtLeast = 0, bool Required = false, bool AtTable = false, bool? Shared = null);
    private sealed record ChoiceRow(string Line = "", string Recipe = "", bool Usual = false, bool CanBuy = false);
    private sealed record KindRow(string Name, string[]? Sauce = null, string[]? Topping = null, string[]? Garnish = null);
}
