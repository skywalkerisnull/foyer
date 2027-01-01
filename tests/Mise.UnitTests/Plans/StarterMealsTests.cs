using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;
using Mise.Server.Recipes;

namespace Mise.UnitTests.Plans;

public class StarterMealsTests
{
    private static readonly StarterMeals All = StarterMeals.Default;
    private static readonly Dictionary<MealPartKind, string> Words = [];
    private static readonly Dictionary<string, StarterRecipeHere> Here = StarterRecipes.Default.Recipes.ToDictionary(r => r.StarterId, r => new StarterRecipeHere(Guid.NewGuid(), r.Recipe.Title, r.Recipe.Bases));

    public static TheoryData<string> Ids => new(All.Ids);

    private static IEnumerable<Ingredient> Lines(SavedMeal meal) => meal.Parts.SelectMany(p => p.Choices).Select(c => c.Line).Concat(meal.Kinds.SelectMany(k => k.Toppings));

    [Theory]
    [MemberData(nameof(Ids))]
    public void Each_is_a_meal_mise_would_take_and_its_usual_choice_can_be_planned(string id)
    {
        foreach (var have in new[] { Here, [] })
        {
            // A pizza with no dough to put it on, or gelato with none, can't be planned: everything else can.
            if (have.Count == 0 && id is "pizza" or "gelato" or "roast") continue;
            var meal = All.Meal(id, have);
            Assert.Empty(SavedMealRules.Validate(meal));
            Assert.NotEmpty(All.Shows(id));
            Assert.All(Lines(meal), l => Assert.True(l.HasQuantity || l.Meal.RecipeId.Length > 0, l.OriginalText));
            // Each amount was read, and nothing of it left in the name.
            Assert.All(Lines(meal), l => Assert.DoesNotContain(l.Name, char.IsDigit));
            Assert.Null(ChosenMeals.Problem(ChosenMeals.Usual(meal, "usual", null, 6, 229), meal, Words));
        }

        Assert.All(All.RecipesOf(id), r => Assert.Contains(r, Here.Keys));
        Assert.Equal(All.RecipesOf(id).Count, All.Meal(id, Here).Parts.SelectMany(p => p.Choices).Select(c => c.Line.Meal.RecipeId).Where(r => r.Length > 0).Distinct().Count());
    }

    [Fact]
    public void The_pizza_shows_what_a_meal_can_do()
    {
        var pizza = All.Meal("pizza", Here);
        Assert.Equal(["House pizza", "Margherita", "Pepperoni", "Ham and zucchini", "Pesto and bocconcini"], pizza.Kinds.Select(k => k.Name));
        // What's ticked to begin with is the first of them, six times.
        var usual = Assert.Single(ChosenMeals.Usual(pizza, "usual", null, 4, 300).Several.Pizzas);
        Assert.Equal(("House pizza", 6, 229), (usual.Name, usual.Count, usual.WrittenMm));
        Assert.Equal(["tomato pizza sauce 60 g", "mozzarella 70 g", "baby bocconcini 50 g", "pepperoni 30 g", "ham 40 g", "zucchini 40 g", "basil leaves 4"],
            usual.Toppings.Select(t => $"{t.Name.Replace("grated ", "", StringComparison.Ordinal)} {t.Quantity} {t.Unit}".Trim()));
        Assert.Equal(MealPartKind.Garnish, usual.Toppings[^1].Meal.Part);
        // Pesto is a sauce or a garnish, made or bought.
        Assert.Equal([MealPartKind.Sauce, MealPartKind.Garnish], pizza.Parts.Where(p => p.Choices.Any(c => c.Line.Name == "basil pesto" && c.CanBuy && c.Line.Meal.Make)).Select(p => p.Kind));
        Assert.True(pizza.Kinds[4].Toppings[0].Meal is { Make: true, Part: MealPartKind.Sauce });
    }

    [Fact]
    public void Without_its_recipe_a_choice_is_bought_or_left_out()
    {
        var pizza = All.Meal("pizza", new Dictionary<string, StarterRecipeHere> { ["same-day-pizza-dough"] = new(Guid.NewGuid(), "Same-day pizza dough", 4), ["slow-ferment-pizza-dough"] = new(Guid.NewGuid(), "Three-day pizza dough", 0) });
        // The home's own three-day dough doesn't say what bases it makes, so the other is the usual.
        Assert.True(Assert.Single(pizza.Parts[0].Choices).Usual);
        Assert.Equal("Same-day pizza dough", pizza.Parts[0].Choices[0].Line.Name);
        var pesto = pizza.Parts[1].Choices.Single(c => c.Line.Name == "basil pesto");
        Assert.Equal((false, false, ""), (pesto.CanBuy, pesto.Line.Meal.Make, pesto.Line.Meal.RecipeId));
    }
}
