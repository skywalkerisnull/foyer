using Mise.Contracts.Plans.V1;

namespace Mise.Server.Plans;

/// <summary>A plan entry as far as shopping is concerned.</summary>
/// <remarks><paramref name="Finished"/>: a FREEZER entry whose batch has a recipe that finishes it, bought for its <paramref name="Servings"/>.</remarks>
public sealed record ShoppingCandidate(Guid Id, MealKind Kind, MealEntryStatus Status, DateOnly ShoppingWeek, Guid? LeftoversOf, int Servings, int ExtraToFreeze,
    bool Finished = false, bool Pizza = false);

/// <summary>Which entries a week's shopping buys for, and for how many.</summary>
public static class ShoppingSources
{
    /// <summary>
    /// Each PLANNED RECIPE entry shopped in <paramref name="weekStart"/>, mapped to its servings plus extra to
    /// freeze plus the servings of the PLANNED leftovers made from it (whatever week those fall in); and each PLANNED
    /// FREEZER entry with a finishing recipe, mapped to its servings (that recipe is bought for them).
    /// A pizza meal is always there, and never for more on account of its leftovers: it's bought for the pizzas made.
    /// </summary>
    public static IReadOnlyDictionary<Guid, int> ServingsToBuy(DateOnly weekStart, IEnumerable<ShoppingCandidate> entries)
    {
        var all = entries.ToList();
        var result = all
            .Where(e => e.Kind == MealKind.Recipe && e.Status == MealEntryStatus.Planned && e.ShoppingWeek == weekStart)
            .ToDictionary(e => e.Id, e => e.Pizza ? Math.Max(1, e.Servings) : e.Servings + e.ExtraToFreeze);
        var pizzas = all.Where(e => e.Pizza).Select(e => e.Id).ToHashSet();
        foreach (var frozen in all.Where(e => e is { Kind: MealKind.Freezer, Status: MealEntryStatus.Planned, Finished: true } && e.ShoppingWeek == weekStart))
        {
            result[frozen.Id] = frozen.Servings;
        }

        foreach (var leftovers in all.Where(e => e.Kind == MealKind.Leftovers && e.Status == MealEntryStatus.Planned))
        {
            if (leftovers.LeftoversOf is { } source && !pizzas.Contains(source) && result.TryGetValue(source, out var servings))
            {
                result[source] = servings + leftovers.Servings;
            }
        }

        return result;
    }
}
