using Feeding.Models.Solids;

namespace Feeding.Services;

public enum FoodState { NotYet, Fine, DueSoon, Due, Overdue, Reacted }

/// <summary>An allergen, everything made from it, and whether a reaction may have been to it.</summary>
public sealed record AllergenGroup(SolidFood Top, IReadOnlyList<SolidFood> Foods, bool Reacted);

/// <summary>What counts as an allergen's, how often it's meant to be given, and whether it's due. Foods come with their kinds and links.</summary>
public static class FoodRules
{
    public static bool IsAllergen(SolidFood food) => food.Classifications.Any(c => string.Equals(c.Name, "Allergen", StringComparison.OrdinalIgnoreCase));

    /// <summary>In days: the food's own, else the least of its kinds'. 0 is once only, and null is nothing set.</summary>
    public static int? EveryDays(SolidFood food)
    {
        if (food.DefaultFrequencyDays is { } own) return own;
        var kinds = food.Classifications.Select(c => c.DefaultFrequencyDays).OfType<int>().ToList();
        return kinds.Where(d => d > 0).Select(d => (int?)d).Min() ?? (kinds.Contains(0) ? 0 : null);
    }

    /// <summary>One for each allergen that isn't made from another, with everything made from it. One that's been deleted heads no group, and hides none made from it.</summary>
    public static IReadOnlyList<AllergenGroup> Groups(IReadOnlyCollection<SolidFood> foods, IReadOnlyCollection<int> suspected)
    {
        var below = Below(foods);
        var allergens = foods.Where(f => !f.IsDeleted && IsAllergen(f)).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.Id).ToList();
        var from = allergens.ToDictionary(f => f.Id, f => From([f.Id], below));
        var reacted = Reacted(foods, suspected);
        // Two that are each made from the other are one group, under the first added.
        return [.. allergens.Where(f => !allergens.Any(other => other.Id != f.Id && from[other.Id].Contains(f.Id) && (!from[f.Id].Contains(other.Id) || other.Id < f.Id)))
            .Select(f => new AllergenGroup(f, [.. foods.Where(g => from[f.Id].Contains(g.Id))], reacted.Contains(f.Id)))];
    }

    /// <summary>
    /// Nothing here may be said to be due: what's suspected of a reaction, everything made from it, and the whole of any allergen it's made from. After one to yoghurt, that's milk
    /// and cheese as well. After one to egg it's an omelette, but not the milk in it. A deleted allergen still counts.
    /// </summary>
    public static IReadOnlySet<int> Reacted(IReadOnlyCollection<SolidFood> foods, IReadOnlyCollection<int> suspected)
    {
        var below = Below(foods);
        var all = From(suspected, below);
        foreach (var allergen in foods.Where(IsAllergen))
            if (From([allergen.Id], below) is var its && suspected.Any(its.Contains)) all.UnionWith(its);
        return all;
    }

    /// <summary>These, and everything made from them.</summary>
    public static IReadOnlySet<int> AndMadeFrom(IReadOnlyCollection<SolidFood> foods, IReadOnlyCollection<int> these) => From(these, Below(foods));

    public static FoodState State(DateOnly? last, int? everyDays, DateOnly today, bool reacted)
    {
        // Before anything else: nothing here may suggest giving it again.
        if (reacted) return FoodState.Reacted;
        if (last is not { } given) return FoodState.NotYet;
        if (everyDays is not > 0 || given >= today) return FoodState.Fine;
        return (given.DayNumber + everyDays.Value - today.DayNumber) switch { < 0 => FoodState.Overdue, 0 => FoodState.Due, <= 2 => FoodState.DueSoon, _ => FoodState.Fine };
    }

    private static Dictionary<int, int[]> Below(IReadOnlyCollection<SolidFood> foods)
    {
        var known = foods.Select(f => f.Id).ToHashSet();
        return foods.ToDictionary(f => f.Id, f => f.HierarchyAsParent.Select(l => l.ChildId).Where(known.Contains).ToArray());
    }

    private static HashSet<int> From(IEnumerable<int> start, Dictionary<int, int[]> below)
    {
        var (found, next) = (new HashSet<int>(), new Stack<int>(start));
        while (next.TryPop(out var id))
            if (found.Add(id) && below.TryGetValue(id, out var children))
                foreach (var child in children) next.Push(child);
        return found;
    }
}
