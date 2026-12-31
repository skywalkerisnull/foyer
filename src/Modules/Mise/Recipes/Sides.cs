using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Recipes;

/// <summary>Whether starting to cook a recipe offers "Add a side": what the recipe says, else what it's served as.</summary>
public static class Sides
{
    // Used only when nobody has said what it's served as.
    private static readonly HashSet<string> NotMeals = new(StringComparer.OrdinalIgnoreCase)
        { "dessert", "desserts", "sauce", "sauces", "side", "sides", "side dish", "side dishes" };

    public static bool Offered(SidesOffer offer, Course course, IEnumerable<string> tags) => offer switch
    {
        SidesOffer.Yes => true,
        SidesOffer.No => false,
        _ => course switch
        {
            Course.Sauce or Course.Side or Course.Dessert => false,
            Course.Unspecified => !tags.Any(NotMeals.Contains),
            _ => true,
        },
    };
}
