namespace Mise.Server.Pantry;

/// <summary>
/// Matches an ingredient we have ("zucchinis") against recipe ingredient names ("large zucchini"):
/// every word of what we have must appear, in order, in the recipe's name, ignoring case and plurals. What we have may end
/// in the form it's kept in ("garlic cloves", "basil leaves"): those words needn't be in the recipe's name, so "garlic"
/// still finds it, but anything else must ("garlic bread" isn't garlic).
/// </summary>
public static class IngredientMatch
{
    private static readonly char[] Separators = [' ', '\t', ',', '(', ')', '/', '-', '.', ';', ':'];

    public static string[] Words(string name) =>
        name.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries)
            .Select(Plans.ShoppingListBuilder.Singular)
            .ToArray();

    // Singular forms, as Words gives them ("leaves" → "leave").
    private static readonly HashSet<string> FormWords = new(StringComparer.Ordinal)
    {
        "clove", "bulb", "head", "sprig", "stalk", "leaf", "leave", "bunch", "rasher", "knob",
    };

    public static bool Matches(string[] have, string[] ingredient)
    {
        if (Contains(ingredient, have)) return true;
        // "garlic cloves" for "garlic": let go of the form words at the end, keeping at least one word.
        var food = have.Length;
        while (food > 1 && FormWords.Contains(have[food - 1])) food--;
        return food < have.Length && Contains(ingredient, have[..food]);
    }

    /// <summary>Whether every word of <paramref name="have"/> appears, in order and together, in <paramref name="ingredient"/>.</summary>
    private static bool Contains(string[] ingredient, string[] have)
    {
        if (have.Length == 0 || have.Length > ingredient.Length) return false;
        for (var start = 0; start + have.Length <= ingredient.Length; start++)
        {
            var all = true;
            for (var i = 0; i < have.Length && all; i++) all = ingredient[start + i] == have[i];
            if (all) return true;
        }

        return false;
    }

    /// <summary>
    /// Names where one word is another food altogether, with that word: peas aren't snow peas. Only what is plainly something else, for a
    /// miss is asked about on the shopping list, while a wrong match leaves dinner without it.
    /// </summary>
    private static readonly (string[] Name, string Isnt)[] OtherFoods =
    [
        .. new[]
        {
            ("snow peas", "peas"), ("snap peas", "peas"), ("split peas", "peas"), ("sweet potatoes", "potatoes"), ("spring onions", "onions"),
            ("peanut butter", "butter"), ("almond butter", "butter"), ("butter beans", "butter"), ("butter lettuce", "butter"),
            ("coconut milk", "milk"), ("almond milk", "milk"), ("oat milk", "milk"), ("soy milk", "milk"), ("condensed milk", "milk"), ("evaporated milk", "milk"),
            ("coconut milk", "coconut"), ("coconut cream", "cream"), ("sour cream", "cream"), ("ice cream", "cream"), ("cream cheese", "cream"), ("cream of tartar", "cream"),
            ("rice vinegar", "rice"), ("rice wine", "rice"), ("rice noodles", "rice"), ("rice paper", "rice"), ("rice flour", "rice"), ("egg noodles", "eggs"),
            ("chicken stock", "chicken"), ("beef stock", "beef"), ("fish stock", "fish"), ("vegetable stock", "vegetables"), ("fish sauce", "fish"), ("oyster sauce", "oysters"),
            ("tomato paste", "tomatoes"), ("tomato sauce", "tomatoes"), ("garlic powder", "garlic"), ("onion powder", "onions"), ("garlic bread", "garlic"),
            ("cayenne pepper", "pepper"), ("lemon grass", "lemons"), ("corn chips", "corn"),
        }.Select(f => (Words(f.Item1), Words(f.Item2)[0])),
    ];

    /// <summary>
    /// Whether what we have will do for an ingredient: <see cref="Matches(string[], string[])"/>, but not by the word of another food's name ("peas" for
    /// "snow peas"), and frozen or not is the same food. A warning goes by <see cref="Matches(string[], string[])"/>, which would rather warn too often.
    /// </summary>
    public static bool IsOnHand(string[] have, string[] ingredient)
    {
        if (have is ["frozen", _, ..] && IsOnHand(have[1..], ingredient)) return true;
        if (!Matches(have, ingredient)) return false;
        var food = have.Length;
        while (food > 1 && FormWords.Contains(have[food - 1])) food--;
        // Several words of it are the name itself, or as good as.
        if (food > 1) return true;
        return Enumerable.Range(0, ingredient.Length).Any(at => ingredient[at] == have[0] && !IsInOtherFood(ingredient, at));
    }

    private static bool IsInOtherFood(string[] ingredient, int at) => OtherFoods.Any(f =>
        f.Isnt == ingredient[at] && Array.IndexOf(f.Name, f.Isnt) is var its && at >= its && at - its + f.Name.Length <= ingredient.Length && ingredient.AsSpan(at - its, f.Name.Length).SequenceEqual(f.Name));

    public static bool Matches(string have, string ingredient) => Matches(Words(have), Words(ingredient));
}
