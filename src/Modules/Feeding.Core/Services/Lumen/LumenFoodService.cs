using Feeding.Models.Solids;
using Feeding.Services.Ui;

namespace Feeding.Services.Lumen;

/// <summary>
/// Read-only food-catalog + introduction insight for Lumen (ADR-0009 Wave 2 /
/// FEAT lumen-food-recommendations). Lets the model ground meal ideas in what
/// foods/meals exist, what's been tried, allergen-group coverage, and reactions —
/// not just what's been logged.
/// </summary>
public sealed class LumenFoodService
{
    private readonly SolidsService _solids;
    private readonly MealService _meals;
    private readonly FoodReactionService _reactions;
    private readonly ITimezoneSessionService _tz;

    public LumenFoodService(SolidsService solids, MealService meals, FoodReactionService reactions, ITimezoneSessionService tz)
    {
        _solids = solids; _meals = meals; _reactions = reactions; _tz = tz;
    }

    /// <summary>The defined catalog: meals (+ components) and foods/ingredients (+ classifications, last-eaten).</summary>
    public async Task<object> GetCatalogAsync()
    {
        var foods = await _solids.GetFoodsAsync();
        var meals = await _meals.GetMealsAsync();
        var today = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(DateTime.UtcNow));
        var logs = await _solids.GetLogsInRangeAsync(today.AddDays(-180), today);
        var lastByFood = logs.GroupBy(l => l.FoodId).ToDictionary(g => g.Key, g => g.Max(x => x.LogDate));
        var byId = foods.ToDictionary(f => f.Id);
        var reacted = (await _solids.GetReactedAsync()).Ids;

        return new
        {
            meals = meals.Select(m => new
            {
                name = m.Name,
                foods = m.Components.Select(c => c.Food?.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList(),
                // The meal's combined allergen content — union of each component's
                // EFFECTIVE allergens (resolved up the ingredient hierarchy) so a
                // plan/recommendation can avoid doubling allergens.
                allergens = m.Components.Where(c => c.Food is not null)
                    .SelectMany(c => EffectiveAllergens(c.Food!, byId))
                    .Distinct().OrderBy(n => n).ToList(),
                // Something in it may have caused a reaction: never to be suggested.
                reaction = m.Components.Any(c => reacted.Contains(c.FoodId)),
            }),
            foods = foods.Select(f => new
            {
                name = f.Name,
                tier = f.Tier.ToString(),
                // A food's full allergen/classification set — its own groups PLUS any
                // inherited via the ingredient hierarchy (e.g. Bread → Flour → Gluten,
                // or a multi-nut flour covering several nut groups).
                allergens = EffectiveAllergens(f, byId).OrderBy(n => n).ToList(),
                reaction = reacted.Contains(f.Id),
                lastEaten = lastByFood.TryGetValue(f.Id, out var d) ? d.ToString("dd/MM/yyyy") : null,
            }),
        };
    }

    /// <summary>Allergen-group coverage, recent firsts, reactions to avoid, and foods not yet tried.</summary>
    public async Task<object> GetIntroductionsAsync()
    {
        var today = DateOnly.FromDateTime(_tz.ConvertUtcToUserLocal(DateTime.UtcNow));
        var allergens = await _solids.GetAllergenSummaryAsync(today);
        var firsts = await _solids.GetRecentRootIntroductionsAsync(8);
        var foods = await _solids.GetFoodsAsync();
        var allLogs = await _solids.GetLogsInRangeAsync(today.AddDays(-3650), today);
        var triedIds = allLogs.Select(l => l.FoodId).ToHashSet();
        // However long ago: a reaction doesn't lapse.
        var reactions = await _reactions.GetReactionsInRangeAsync(DateOnly.MinValue, today);
        var reacted = (await _solids.GetReactedAsync()).Ids;

        return new
        {
            allergenGroups = allergens.Select(a => new
            {
                group = a.RootNode?.Name,
                introduced = a.IsIntroduced,
                lastGiven = a.LastGivenDate?.ToString("dd/MM/yyyy"),
                // Never due after a reaction to it, to something made from it, or to what it's in.
                dueForMaintenance = Reacted(a) ? null : a.DueDate?.ToString("dd/MM/yyyy"),
                reaction = Reacted(a),
            }),
            allergenGroupsNotYetIntroduced = allergens.Where(a => !a.IsIntroduced && !Reacted(a)).Select(a => a.RootNode?.Name).Where(n => n is not null),
            recentFirsts = firsts.Select(f => new { food = f.Root?.Name, date = f.Date.ToString("dd/MM/yyyy"), via = f.ViaMeal ?? f.ViaFood }),
            foodsNotYetTried = foods.Where(f => !triedIds.Contains(f.Id) && !reacted.Contains(f.Id)).Select(f => f.Name),
            // By name: everything a reaction may have been to, and all that's made from it.
            doNotSuggest = foods.Where(f => reacted.Contains(f.Id)).Select(f => f.Name),
            reactionsToAvoid = reactions.OrderByDescending(r => r.ObservedAt).Select(r => new
            {
                foods = r.SuspectedFoods.Select(f => f.Name),
                suspected = r.SuspectedCause,
                severity = r.Severity.InWords(),
                date = _tz.ConvertUtcToUserLocal(r.ObservedAt).ToString("dd/MM/yyyy"),
            }),
        };

        bool Reacted(AllergenGroupSummary a) => a.RootNode is { } root && reacted.Contains(root.Id);
    }

    /// <summary>A food's full allergen/classification set: its own groups plus every
    /// group inherited from ancestor ingredients (walks SolidFoodHierarchy parent
    /// links, so Bread → Flour → Gluten resolves to include Gluten). Cycle-safe.</summary>
    private static HashSet<string> EffectiveAllergens(SolidFood food, IReadOnlyDictionary<int, SolidFood> byId)
    {
        var acc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();
        var stack = new Stack<SolidFood>();
        stack.Push(food);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!seen.Add(node.Id)) continue;
            foreach (var c in node.Classifications) acc.Add(c.Name);
            foreach (var link in node.HierarchyAsChild ?? Enumerable.Empty<SolidFoodHierarchy>())
                if (byId.TryGetValue(link.ParentId, out var parent)) stack.Push(parent);
        }
        return acc;
    }
}
