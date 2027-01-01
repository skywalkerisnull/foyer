using Mise.Contracts.Plans.V1;

namespace Mise.Server.Plans;

/// <summary>Finding a meal by its name, its other names or what its parts can be, best first (ADR-0017). Pure.</summary>
public static class MealSearch
{
    /// <summary>How well words match a meal: 0 is its very name, 1 its name starts so, 2 a word of it does, 3 it's in the name, 4 another name, 5 something in it; null isn't a match.</summary>
    public static int? Rank(SavedMeal meal, string query)
    {
        var words = Key(query);
        if (words.Length == 0) return 0;
        if (Rank(meal.Name, words) is { } byName) return byName;
        if (meal.OtherNames.Any(n => Rank(n, words) is not null)) return 4;
        return meal.Dishes.Select(d => d.Title).Concat(meal.Parts.SelectMany(p => p.Choices).Select(c => c.Line.Name)).Concat(meal.Kinds.Select(k => k.Name))
            .Any(t => Rank(t, words) is not null) ? 5 : null;
    }

    /// <summary>The same for any one name, such as a recipe's title: 0 to 3, or null.</summary>
    public static int? Rank(string name, string query)
    {
        var (title, words) = (Key(name), Key(query));
        if (words.Length == 0) return 0;
        var at = title.IndexOf(words, StringComparison.Ordinal);
        return at < 0 ? null : title == words ? 0 : at == 0 ? 1 : title.Contains(" " + words, StringComparison.Ordinal) ? 2 : 3;
    }

    /// <summary>The meals words find, best first, and by name among those as good.</summary>
    public static IReadOnlyList<SavedMeal> Find(IEnumerable<SavedMeal> meals, string? query) => string.IsNullOrWhiteSpace(query) ? [.. meals]
        : [.. meals.Select(m => (Meal: m, Rank: Rank(m, query))).Where(m => m.Rank is not null).OrderBy(m => m.Rank).ThenBy(m => m.Meal.Name, StringComparer.OrdinalIgnoreCase).Select(m => m.Meal)];

    private static string Key(string text) => TakeawayRules.NameKey(text);
}
