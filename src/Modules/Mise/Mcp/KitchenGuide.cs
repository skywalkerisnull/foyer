namespace Mise.Server.Mcp;

/// <summary>Mise for AI assistants (its ADR-0008), offered with the other parts' at <c>/mcp</c>. Every tool calls the API as the person asking.</summary>
internal static class KitchenGuide
{
    public static readonly Type[] Tools = [typeof(PlanTools), typeof(RecipeTools), typeof(ShoppingTools), typeof(KitchenTools), typeof(CookTools), typeof(PeopleTools)];

    public const string Text =
        """
        Mise is a family's kitchen: their recipes, the week's meal plan, the shopping list, the pantry and the freezer.
        Weeks run Saturday to Friday; dates are YYYY-MM-DD in the household's own time zone. Call get_household first for today's date,
        who eats here and what they can't eat: never plan a meal with someone's allergy in it without saying so.
        Everything the app does can be done here. Planning, recipes, people and the freezer need an adult; a child can look,
        vote, cook, and change the pantry. Ingredients can be written plainly ("2 cups flour, sifted").
        """;
}
