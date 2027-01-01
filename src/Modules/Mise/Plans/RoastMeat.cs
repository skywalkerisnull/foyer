using Mise.Contracts.Recipes.V1;
using Mise.Server.Pantry;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>
/// Which of a recipe's lines is the meat its roast guide is about, so its weight can be asked for where it's bought. Pure. It goes
/// by the words: the animal the guide names, and the cuts. What's made from meat (stock, gravy) isn't it. Of several that could be,
/// it's the one named best that no other outweighs, or one at least twice as heavy as each other. Anything less sure isn't said.
/// </summary>
public static class RoastMeat
{
    private static readonly HashSet<string> Animals = Set("beef lamb pork veal chicken turkey duck goose venison kangaroo mutton hogget goat ham");

    private static readonly HashSet<string> Cuts = Set("rib eye scotch fillet rump sirloin topside silverside blade round leg shoulder loin belly rack brisket chuck girello backstrap striploin porterhouse tenderloin "
        + "joint roast knuckle shank neck breast drumstick thigh maryland crown butterflied");

    // Made from it, or eaten with it, or another food cut the same way ("anchovy fillets", "ribs of celery").
    private static readonly HashSet<string> Isnt = Set("stock broth gravy salt seasoning rub sauce mince minced fat dripping powder cube glaze marinade spice mustard sausage bacon lard jelly paste pate liver flavour flavoured "
        + "anchovy fish salmon tuna barramundi snapper celery pumpkin bean mace potato capsicum vegetable carrot parsnip onion garlic beetroot chestnut pepper");

    private static HashSet<string> Set(string words) => new(IngredientMatch.Words(words), StringComparer.Ordinal);

    /// <summary>The line among <paramref name="lines"/> (those used) that is the meat; null when it can't be told.</summary>
    /// <param name="guide">The roast guide's name ("Beef: rump or sirloin roast"); empty for a recipe timed per kg without one.</param>
    public static Ingredient? Find(IReadOnlyList<Ingredient> lines, string guide)
    {
        var about = IngredientMatch.Words(guide).ToHashSet(StringComparer.Ordinal);
        var animals = about.Where(Animals.Contains).ToHashSet(StringComparer.Ordinal);
        var all = lines.Select(l => (Line: l, Score: Score(IngredientMatch.Words(l.Name), about, animals), Grams: Grams(l))).Where(c => c.Score > 0).ToList();
        if (all.Count <= 1) return all.Count == 0 ? null : all[0].Line;

        var best = all.Max(c => c.Score);
        var named = all.Where(c => c.Score == best).ToList();
        // One without a weight in the recipe can't be compared.
        if (named is [var one] && all.TrueForAll(c => one.Grams is null || c.Grams is null || c.Grams <= one.Grams)) return one.Line;
        if (all.Exists(c => c.Grams is null)) return null;
        var heavy = all.OrderByDescending(c => c.Grams).ToList();
        return heavy[0].Grams >= 2 * heavy[1].Grams ? heavy[0].Line : null;
    }

    /// <summary>How well a name says it's the meat: the guide's animal most, then the guide's cuts, then any cut; 0 when it isn't meat.</summary>
    private static int Score(string[] words, HashSet<string> about, HashSet<string> animals)
    {
        if (words.Any(Isnt.Contains)) return 0;
        var animal = words.Where(Animals.Contains).ToList();
        // The chicken in a beef roast isn't the roast.
        if (animals.Count > 0 && animal.Count > 0 && !animal.Exists(animals.Contains)) return 0;
        return (animal.Count > 0 ? 4 : 0) + words.Where(Cuts.Contains).Distinct(StringComparer.Ordinal).Sum(w => about.Contains(w) ? 2 : 1);
    }

    private static double? Grams(Ingredient line) => !line.HasQuantity ? null : line.Unit.Trim().ToLowerInvariant() switch
    {
        "g" => line.Quantity,
        "kg" => line.Quantity * 1000,
        _ => null,
    };
}
