namespace Mise.Server.Mcp;

/// <summary>Mise for AI assistants (its ADR-0008), offered with the other parts' at <c>/mcp</c>. Every tool calls the API as the person asking.</summary>
internal static class KitchenGuide
{
    public static readonly Type[] Tools = [typeof(PlanTools), typeof(RecipeTools), typeof(RecipeNoteTools), typeof(ShoppingTools), typeof(KitchenTools), typeof(CookTools), typeof(PeopleTools), typeof(PizzaTools), typeof(MealTools)];

    public const string Text =
        """
        Mise is a family's kitchen: their recipes, the week's meal plan, the shopping list, the pantry and the freezer.
        Any day of a week finds that week, and its week_start is the day weeks start on here; dates are YYYY-MM-DD in the household's own time zone. Call get_household first for today's date,
        who eats here and what they can't eat: never plan a meal with someone's allergy in it without saying so.
        Everything the app does can be done here. Planning, recipes, people and the freezer need an adult; a child can look,
        vote, cook, and change the pantry. A recipe can take days (dough in the fridge, a marinade): its early parts are on the plan on their own days. When someone names a meal (pizza, tacos, a roast), look in list_saved_meals before search_recipes: a saved meal has parts to choose from, and plan_saved_meal plans what's chosen, each with its recipes and its shopping. Say what's usual and ask only what matters. Homemade pizza with no saved meal is planned with plan_pizza, not plan_meal: it buys for the pizzas made. Ingredients can be written plainly ("2 cups flour, sifted", or with a second measure "500 g flour (4 cups)").
        """;

    /// <summary>For Lumen besides (Foyer's ADR-0011).</summary>
    public const string ForLumen =
        """
        In Mise: say so whenever a meal has something in it that someone eating can't have, and never call a meal safe for an allergy: say what the recipe lists and that the packet has the last word.
        For how long food keeps, or how hot meat must be, use only what Mise's own tools say.
        Pages: /mise/plan is the week, /mise/shopping the list, /mise/recipes/{id} a recipe, /mise/pantry the pantry, /mise/freezer the freezer.
        """;
}
