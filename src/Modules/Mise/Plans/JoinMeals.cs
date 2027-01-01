using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Plans;

/// <summary>Saved meals that are nearly the same, as one with a choice (ADR-0017). Offered and previewed, never done by itself. Pure.</summary>
public static class JoinMeals
{
    public const int Most = 8;

    /// <summary>The saved meals that differ by only one part, in groups of two or more. A meal is in one group at most.</summary>
    public static IReadOnlyList<IReadOnlyList<SavedMeal>> Alike(IReadOnlyList<SavedMeal> meals)
    {
        var groups = new List<IReadOnlyList<SavedMeal>>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        List<SavedMeal> plain = [.. meals.Where(m => !m.HasChoices && m.Several is null)];
        foreach (var first in plain)
        {
            if (taken.Contains(first.Id)) continue;
            List<SavedMeal> group = [first, .. plain.Where(m => m != first && !taken.Contains(m.Id) && DiffersByOne(first, m)).Take(Most - 1)];
            if (group.Count < 2) continue;
            groups.Add(group);
            foreach (var meal in group) taken.Add(meal.Id);
        }

        return groups;
    }

    /// <summary>"They differ only by the sauce": the part's word, lower case; null when it isn't one part.</summary>
    public static string? Difference(IReadOnlyList<SavedMeal> meals, IReadOnlyDictionary<MealPartKind, string> words)
    {
        var parts = meals.Select(Merged).ToList();
        List<SavedMealPart> differ = [.. parts.SelectMany(p => p).DistinctBy(KeyOf).Where(part => parts.Select(all => Things(all.FirstOrDefault(p => KeyOf(p) == KeyOf(part)))).Distinct(StringComparer.Ordinal).Count() > 1)];
        return differ is [var one] ? PartKinds.Word(one.Kind, one.Word, words).ToLowerInvariant() : null;
    }

    private static bool DiffersByOne(SavedMeal a, SavedMeal b)
    {
        var (ours, theirs) = (Merged(a), Merged(b));
        List<(MealPartKind, string)> keys = [.. ours.Concat(theirs).Select(KeyOf).Distinct()];
        var same = keys.Count(k => Things(ours.FirstOrDefault(p => KeyOf(p) == k)) == Things(theirs.FirstOrDefault(p => KeyOf(p) == k)));
        return same > 0 && same == keys.Count - 1;
    }

    /// <summary>The one meal: where they agree it's fixed, and where they don't it's a choice whose usual is the first meal's.</summary>
    public static SavedMeal Join(IReadOnlyList<SavedMeal> meals, string name)
    {
        var all = meals.Select(Merged).ToList();
        var joined = new SavedMeal { Id = meals[0].Id, Name = name.Trim() is { Length: > 0 } said ? said : meals[0].Name, Several = meals[0].Several?.Clone(), CreateTime = meals[0].CreateTime };
        joined.OtherNames.AddRange(meals.Select(m => m.Name).Concat(meals.SelectMany(m => m.OtherNames)).Where(n => TakeawayRules.NameKey(n) != TakeawayRules.NameKey(joined.Name))
            .DistinctBy(TakeawayRules.NameKey).Take(SavedMealRules.OtherNamesMax));
        foreach (var key in all.SelectMany(p => p).Select(KeyOf).Distinct())
        {
            var theirs = all.Select(parts => parts.FirstOrDefault(p => KeyOf(p) == key)).ToList();
            var first = theirs.First(p => p is not null)!;
            var part = first.Clone();
            part.Choices.Clear();
            part.Choices.AddRange(theirs.Where(p => p is not null).SelectMany(p => p!.Choices).DistinctBy(ThingOf).Take(SavedMealRules.ChoicesMax).Select(c =>
            {
                var choice = c.Clone();
                choice.Usual = theirs[0]?.Choices.Any(x => x.Usual && ThingOf(x) == ThingOf(c)) == true;
                return choice;
            }));
            part.PickMany = theirs.Any(p => p is not null && (p.PickMany || p.Choices.Count(c => c.Usual) > 1));
            part.Required = theirs.All(p => p?.Required == true);
            joined.Parts.Add(part);
        }

        return joined;
    }

    /// <summary>Its parts with those of a kind and word put together: a fixed meal has one for each side.</summary>
    private static List<SavedMealPart> Merged(SavedMeal meal) => [.. meal.Parts.GroupBy(KeyOf).Select(g =>
    {
        var part = g.First().Clone();
        part.Choices.AddRange(g.Skip(1).SelectMany(p => p.Choices).Select(c => c.Clone()));
        part.PickMany |= g.Count() > 1;
        return part;
    })];

    private static (MealPartKind, string) KeyOf(SavedMealPart part) => (part.Kind, part.Word.Trim().ToLowerInvariant());
    private static string ThingOf(SavedMealChoice choice) => choice.Line.Meal is { RecipeId.Length: > 0 } meal ? meal.RecipeId : ShoppingListBuilder.Key(choice.Line.Name);
    private static string Things(SavedMealPart? part) => part is null ? "" : string.Join('|', part.Choices.Select(ThingOf).Order(StringComparer.Ordinal));
}
