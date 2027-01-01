using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Plans;

/// <summary>What a part of a meal is usually called, and how it usually goes: each can be changed on the meal.</summary>
/// <param name="Many">The word for several: "toppings".</param>
/// <param name="PickMany">Whether several are picked.</param>
/// <param name="Shared">For a meal that makes several: the same for all of them.</param>
/// <param name="Course">What a recipe picked for it is served as.</param>
public sealed record PartKind(MealPartKind Kind, string Word, string Many, bool PickMany, bool Shared, Course Course);

/// <summary>The parts a meal can have (ADR-0017), in the order a meal is usually built. Pure.</summary>
public static class PartKinds
{
    public static IReadOnlyList<PartKind> All { get; } =
    [
        new(MealPartKind.Base, "Base", "bases", false, true, Course.Side),
        new(MealPartKind.Bread, "Bread or wrap", "breads and wraps", false, true, Course.Side),
        new(MealPartKind.Main, "Main", "mains", false, false, Course.Main),
        new(MealPartKind.Seasoning, "Seasoning", "seasonings", true, false, Course.Sauce),
        new(MealPartKind.Broth, "Broth", "broths", false, true, Course.Main),
        new(MealPartKind.Sauce, "Sauce", "sauces", false, false, Course.Sauce),
        new(MealPartKind.Filling, "Filling", "fillings", true, false, Course.Side),
        new(MealPartKind.Topping, "Topping", "toppings", true, false, Course.Side),
        new(MealPartKind.MixIn, "Mix-in", "mix-ins", true, false, Course.Side),
        new(MealPartKind.Salad, "Salad", "salads", true, true, Course.Side),
        new(MealPartKind.Side, "Side", "sides", true, true, Course.Side),
        new(MealPartKind.Garnish, "Garnish", "garnishes", true, false, Course.Sauce),
    ];

    /// <summary>A kind nobody has said is a topping, as a pizza's lines always were.</summary>
    public static PartKind Of(MealPartKind kind) => All.FirstOrDefault(k => k.Kind == kind) ?? All.First(k => k.Kind == MealPartKind.Topping);

    /// <summary>The part a dish of a fixed meal is, from the course it's served as.</summary>
    public static MealPartKind Of(Course course) => course switch
    {
        Course.Main or Course.Entree => MealPartKind.Main,
        Course.Sauce => MealPartKind.Sauce,
        _ => MealPartKind.Side,
    };

    /// <summary>
    /// The home's own words (<c>mise.part_words</c>), written "Sauce = Gravy; Garnish = To finish". What doesn't read as that is left out.
    /// </summary>
    public static IReadOnlyDictionary<MealPartKind, string> Words(string setting)
    {
        var words = new Dictionary<MealPartKind, string>();
        foreach (var one in setting.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (one.Split('=', 2, StringSplitOptions.TrimEntries) is not [var usual, { Length: > 0 and <= MealLines.WordMax } own]) continue;
            if (All.FirstOrDefault(k => string.Equals(k.Word, usual, StringComparison.OrdinalIgnoreCase) || string.Equals(k.Many, usual, StringComparison.OrdinalIgnoreCase)
                    || (k.Kind == MealPartKind.Bread && string.Equals(usual, "bread", StringComparison.OrdinalIgnoreCase))) is { } kind) words[kind.Kind] = own;
        }

        return words;
    }

    /// <summary>What a part is called: its own word, else the home's for its kind, else the usual one.</summary>
    public static string Word(MealPartKind kind, string own, IReadOnlyDictionary<MealPartKind, string> words) =>
        own.Trim() is { Length: > 0 } said ? said : words.TryGetValue(Of(kind).Kind, out var home) ? home : Of(kind).Word;
}
