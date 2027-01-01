using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>The pizzas that come with Mise: ordinary amounts on a 30 cm base, all to change once they're added. Pure.</summary>
public static class StarterPizzas
{
    public const int WrittenMm = 300;

    private static readonly (string Id, string Name, string[] Toppings)[] Written =
    [
        ("margherita", "Margherita", ["80 g tomato passata", "100 g fresh mozzarella, torn", "6 basil leaves", "1 tbsp olive oil"]),
        ("marinara", "Marinara", ["90 g tomato passata", "1 clove garlic, thinly sliced", "1 tsp dried oregano", "1 tbsp olive oil"]),
        ("pepperoni", "Pepperoni", ["80 g tomato passata", "100 g grated mozzarella", "50 g pepperoni"]),
        ("ham-and-pineapple", "Ham and pineapple", ["80 g tomato passata", "100 g grated mozzarella", "60 g ham, torn", "60 g pineapple pieces, drained"]),
        ("mushroom", "Mushroom", ["100 g grated mozzarella", "100 g mushrooms, thinly sliced", "1 tsp thyme leaves", "1 tbsp olive oil"]),
        ("vegetable", "Vegetable", ["80 g tomato passata", "90 g grated mozzarella", "60 g red capsicum, thinly sliced", "40 g red onion, thinly sliced", "50 g zucchini, thinly sliced", "8 black olives, halved"]),
        ("three-cheese", "Three cheese", ["80 g grated mozzarella", "40 g blue cheese, crumbled", "20 g grated parmesan"]),
    ];

    /// <summary>As they'd be added, in the order they're best shown.</summary>
    public static IReadOnlyList<(string Id, SavedPizza Pizza)> All { get; } =
        [.. Written.Select(w => (w.Id, new SavedPizza { Name = w.Name, WrittenMm = WrittenMm, Toppings = { w.Toppings.Select(Line) } }))];

    private static Ingredient Line(string text)
    {
        var line = IngredientParser.Parse(text);
        // Basil burns in a hot oven: it goes on once the pizza's out.
        if (line.Name.Contains("basil", StringComparison.OrdinalIgnoreCase)) line.Meal = new MealLine { Part = MealPartKind.Garnish };
        return line;
    }
}
