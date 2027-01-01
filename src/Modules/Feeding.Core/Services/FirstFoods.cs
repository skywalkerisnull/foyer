namespace Feeding.Services;

/// <summary>A food a home can start with.</summary>
/// <param name="Kind">The kind it's put under, made when there isn't one of that name.</param>
/// <param name="MadeFrom">Another of these that it's always made from.</param>
public sealed record FirstFood(string Name, string Kind, bool Allergen = false, string? MadeFrom = null, params string[] AlsoCalled)
{
    private readonly HashSet<string> keys = [.. AlsoCalled.Prepend(Name).Select(FirstFoods.Key)];

    /// <summary>Whether a food of this name is this one: in any case, one or many, or by another name for it.</summary>
    public bool Is(string name) => keys.Contains(FirstFoods.Key(name));
}

/// <summary>
/// The foods a home with a new baby is offered, to choose from. They're plain single foods and the common allergens: no medicine, and nothing of any family's own. Nothing is added until somebody asks for it.
/// </summary>
public static class FirstFoods
{
    private const string FruitAndVegetable = "Fruit & Vegetable", Grain = "Grain", Legume = "Legume", Seed = "Seed", Dairy = "Dairy", Meat = "Meat & Protein", TreeNut = "Tree Nut";

    /// <summary>The badge colours the kinds have always had.</summary>
    public static IReadOnlyDictionary<string, string> Colours { get; } = new Dictionary<string, string>
    {
        [FruitAndVegetable] = "#C8E6C9", [Grain] = "#FFF9C4", [Legume] = "#DCEDC8", [Seed] = "#F8BBD9", [Dairy] = "#BBDEFB", [Meat] = "#FFCCBC", [TreeNut] = "#D7CCC8",
    };

    public static IReadOnlyList<FirstFood> All { get; } =
    [
        .. Plain(FruitAndVegetable, "Apple", "Apricot", "Asparagus", "Avocado", "Banana", "Beetroot", "Blueberry", "Broccoli"), new("Capsicum", FruitAndVegetable, AlsoCalled: ["Bell pepper"]),
        .. Plain(FruitAndVegetable, "Carrot", "Cauliflower", "Corn"), new("Eggplant", FruitAndVegetable, AlsoCalled: ["Aubergine"]), .. Plain(FruitAndVegetable, "Fig", "Garlic"),
        new("Kiwi", FruitAndVegetable, AlsoCalled: ["Kiwifruit", "Kiwi fruit"]),
        .. Plain(FruitAndVegetable, "Leek", "Mango", "Melon", "Mushroom", "Nectarine", "Onion", "Orange", "Parsnip", "Peach", "Pear", "Peas", "Pineapple", "Potato", "Pumpkin", "Raspberry", "Spinach", "Strawberry",
            "Sweet Potato", "Tomato", "Watermelon"),
        new("Zucchini", FruitAndVegetable, AlsoCalled: ["Courgette"]),
        .. Plain(Grain, "Quinoa", "Rice"), new("Barley", Grain, true), new("Oats", Grain, true), new("Wheat", Grain, true),
        .. Plain(Legume, "Chickpeas", "Lentils"), new("Peanuts", Legume, true), new("Soy", Legume, true, AlsoCalled: ["Soya", "Soybean", "Soy bean"]),
        new("Poppy Seeds", Seed), new("Mustard Seeds", Seed, true, AlsoCalled: ["Mustard"]), new("Sesame", Seed, true, AlsoCalled: ["Sesame seed"]),
        new("Cheese", Dairy, true), new("Cow's Milk", Dairy, true, AlsoCalled: ["Milk", "Dairy milk"]),
        .. Plain(Meat, "Beef", "Chicken", "Pork", "Turkey"), new("Tofu", Meat, true, MadeFrom: "Soy"), new("Egg", Meat, true), new("Fish", Meat, true), new("Shellfish", Meat, true),
        .. ((string[])["Almond", "Brazil Nut", "Cashew", "Hazelnut", "Pecan", "Pine Nut", "Pistachio", "Walnut"]).Select(n => new FirstFood(n, TreeNut, true)),
    ];

    private static IEnumerable<FirstFood> Plain(string kind, params string[] names) => names.Select(n => new FirstFood(n, kind));

    /// <summary>One spelling for one and many: "Blueberries" and "blueberry". Only to compare with, never shown.</summary>
    internal static string Key(string name) =>
        string.Join(' ', System.Text.RegularExpressions.Regex.Split(FoodNames.Plain(name).Replace("'", "", StringComparison.Ordinal).Replace("’", "", StringComparison.Ordinal), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).Select(One));

    private static string One(string word) => word.Length <= 3 ? word
        : word.EndsWith("ies", StringComparison.Ordinal) ? word[..^3] + "y"
        : word.EndsWith("oes", StringComparison.Ordinal) || word.EndsWith("ches", StringComparison.Ordinal) || word.EndsWith("shes", StringComparison.Ordinal) ? word[..^2]
        : word.TrimEnd('s');
}
