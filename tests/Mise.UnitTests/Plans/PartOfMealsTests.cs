using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.UnitTests.Plans;

public class PartOfMealsTests
{
    private static SavedMealPart Part(MealPartKind kind, string word, params string[] names) =>
        new() { Kind = kind, ShownWord = word, PickMany = true, Choices = { names.Select(n => new SavedMealChoice { Line = new Ingredient { Name = n, Quantity = 30, Unit = "g" }, Usual = true }) } };

    private static readonly SavedMeal Pizza = new() { Id = "p", Name = "Pizza", HasChoices = true, Several = new MealSeveral { Count = 6, Sized = true, SizeMm = 229 }, Parts = { Part(MealPartKind.Base, "Base"), Part(MealPartKind.Sauce, "Sauce", "tomato paste") } };
    private static readonly SavedMeal Tacos = new() { Id = "t", Name = "Tacos", HasChoices = true, Parts = { Part(MealPartKind.Topping, "Topping", "guacamole", "cheese"), Part(MealPartKind.Salad, "Salad") } };
    private static readonly SavedMeal Roast = new() { Id = "r", Name = "Sunday roast", Dishes = { new SavedDish { RecipeId = "beef" } } };

    private static IReadOnlyList<string> Offered(Recipe recipe) => [.. PartOfMeals.Likely([Pizza, Tacos, Roast], recipe).Select(o => $"{o.Meal.Name}: {o.Part.ShownWord}{(o.Instead is null ? "" : " for " + o.Instead.Line.Name)}")];

    [Fact]
    public void A_likely_part_is_offered_and_nothing_else()
    {
        Assert.Equal(["Pizza: Base"], Offered(new Recipe { Id = "1", Title = "Slow dough", Bases = 4, BaseMm = 300 }));
        Assert.Equal(["Pizza: Sauce"], Offered(new Recipe { Id = "2", Title = "Pizza sauce" }));
        Assert.Equal(["Tacos: Topping for guacamole"], Offered(new Recipe { Id = "3", Title = "Guacamole" }));
        Assert.Equal(["Tacos: Salad"], Offered(new Recipe { Id = "4", Title = "Taco salad" }));
        foreach (var other in new[] { "Apple sauce", "Caesar salad", "Pizza scrolls", "Chocolate cake" }) Assert.Empty(Offered(new Recipe { Id = "5", Title = other }));
    }

    [Fact]
    public void It_takes_the_plain_ones_amount_and_place()
    {
        var recipe = new Recipe { Id = "3", Title = "Guacamole" };
        var choice = PartOfMeals.Choice(PartOfMeals.Likely([Tacos], recipe).Single(), recipe);
        Assert.Equal((30, "g", true, true, true, "3"), (choice.Line.Quantity, choice.Line.Unit, choice.Usual, choice.CanBuy, choice.Line.Meal.Make, choice.Line.Meal.RecipeId));
    }

    [Fact]
    public void A_recipe_is_part_of_what_has_it()
    {
        var pizza = Pizza.Clone();
        pizza.Parts[0].Choices.Add(new SavedMealChoice { Line = new Ingredient { Name = "Slow dough", Meal = new MealLine { RecipeId = "1" } } });
        Assert.Equal(["Pizza"], PartOfMeals.Of([pizza, Tacos, Roast], "1").Select(m => m.Name));
        Assert.Equal(["Sunday roast"], PartOfMeals.Of([pizza, Tacos, Roast], "beef").Select(m => m.Name));
        Assert.Empty(PartOfMeals.Likely([pizza], new Recipe { Id = "1", Title = "Slow dough", Bases = 4, BaseMm = 300 }));
    }
}
