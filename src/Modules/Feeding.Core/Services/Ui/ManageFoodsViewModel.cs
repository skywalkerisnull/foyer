using Feeding.Data;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services.Ui;

/// <summary>
/// Unified entry type backing the Manage Foods page — wraps either a SolidFood
/// or a Meal in a single shape so the List / Cards / Graph views can render
/// them side by side. Classification tags are derived for both: foods use
/// their FoodClassification.Name list, meals use the union of their
/// component foods' classifications (plus a synthetic "meal" marker).
///
/// This is a read-model used by the UI only — not persisted, not part of any
/// DbContext registration.
/// </summary>
public sealed class ManageFoodsEntry
{
    public string Id { get; init; } = string.Empty;   // food:{id} or meal:{id}
    public int RawId { get; init; }
    public bool IsMeal { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Notes { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public int TotalCount { get; init; }
    public int? LastGivenDaysAgo { get; init; }
    public int? IntroducedDaysAgo { get; init; }
    public int? FrequencyDays { get; init; }
    public IReadOnlyList<int> ParentIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<ManageFoodsComponent> Components { get; init; } = Array.Empty<ManageFoodsComponent>();
    public int AllergenComponentCount { get; init; }

    /// <summary>Tier for SolidFood entries (Ingredient / Food). Meals always read as "Meal".</summary>
    public FoodTier? Tier { get; init; }

    public bool IsAllergen => Tags.Contains("allergen", StringComparer.OrdinalIgnoreCase);

    public ManageFoodsStatus Status =>
        TotalCount == 0 || IntroducedDaysAgo == null
            ? ManageFoodsStatus.NotYet
            : (FrequencyDays is > 0 && LastGivenDaysAgo > FrequencyDays
                ? ManageFoodsStatus.Overdue
                : ManageFoodsStatus.Introduced);
}

public sealed record ManageFoodsComponent(int FoodId, string FoodName, string? Quantity, IReadOnlyList<string> Tags);

public enum ManageFoodsStatus { NotYet, Introduced, Overdue }

/// <summary>
/// Loads + flattens foods and meals from the DB into the read-model the Manage
/// Foods page consumes. Pure read-side service; mutations go through
/// SolidsService / MealService.
/// </summary>
public class ManageFoodsViewModel
{
    /// <summary>The canonical classification tags surfaced as filter chips.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> Classifications =
        new[]
        {
            ("allergen",  "Allergen"),
            ("dairy",     "Dairy"),
            ("fruit",     "Fruit"),
            ("vegetable", "Vegetable"),
            ("grain",     "Grain"),
            ("protein",   "Protein"),
            ("iron-rich", "Iron-rich"),
            ("reactive",  "Reactive"),
        };

    private readonly IDbContextFactory<FeedingContext> _factory;

    public ManageFoodsViewModel(IDbContextFactory<FeedingContext> factory)
    {
        _factory = factory;
    }

    public async Task<ManageFoodsSnapshot> LoadAsync(DateOnly today, CancellationToken ct = default)
    {
        using var ctx = _factory.CreateDbContext();

        var foods = await ctx.SolidFoods
            .Include(f => f.Classifications)
            .Include(f => f.HierarchyAsChild)
            .Include(f => f.HierarchyAsParent)
            .OrderBy(f => f.SortOrder).ThenBy(f => f.Name)
            .ToListAsync(ct);

        var meals = await ctx.Meals
            .Include(m => m.Components.OrderBy(c => c.SortOrder).ThenBy(c => c.Id))
                .ThenInclude(c => c.Food)
                    .ThenInclude(f => f.Classifications)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .ToListAsync(ct);

        var allFoodIds = foods.Select(f => f.Id).ToHashSet();
        var foodLogStats = await ctx.SolidFoodLogs
            .Where(l => allFoodIds.Contains(l.FoodId))
            .GroupBy(l => l.FoodId)
            .Select(g => new
            {
                FoodId = g.Key,
                Count = g.Count(),
                LastDate = g.Max(l => l.LogDate),
                FirstDate = g.Min(l => l.LogDate),
            })
            .ToListAsync(ct);
        var foodStats = foodLogStats.ToDictionary(x => x.FoodId);

        var mealIds = meals.Select(m => m.Id).ToHashSet();
        var mealLogStats = await ctx.MealLogs
            .Where(m => mealIds.Contains(m.MealId))
            .GroupBy(m => m.MealId)
            .Select(g => new
            {
                MealId = g.Key,
                Count = g.Count(),
                LastDate = g.Max(l => l.LogDate),
                FirstDate = g.Min(l => l.LogDate),
            })
            .ToListAsync(ct);
        var mealStats = mealLogStats.ToDictionary(x => x.MealId);

        static int? DaysAgo(DateOnly? d, DateOnly today)
            => d is null ? null : today.DayNumber - d.Value.DayNumber;

        // Pre-compute classification tags for every food first, then do a
        // second pass that walks up each food's parent hierarchy and unions
        // in the parents' tags. So Greek Yoghurt (Allergen) inherits from
        // Cow's Milk (Allergen + Dairy) and ends up tagged Allergen + Dairy
        // without the user having to redundantly tag every derived food.
        var foodById = foods.ToDictionary(f => f.Id);
        var ownTags = foods.ToDictionary(f => f.Id, BuildFoodTags);
        var effectiveTags = foods.ToDictionary(f => f.Id, f => InheritedTags(f, foodById, ownTags));

        var foodEntries = foods.Select(f =>
        {
            foodStats.TryGetValue(f.Id, out var s);
            return new ManageFoodsEntry
            {
                Id = $"food:{f.Id}",
                RawId = f.Id,
                IsMeal = false,
                Name = f.Name,
                Tags = effectiveTags[f.Id],
                TotalCount = s?.Count ?? 0,
                LastGivenDaysAgo = DaysAgo(s?.LastDate, today),
                IntroducedDaysAgo = DaysAgo(s?.FirstDate, today),
                FrequencyDays = f.DefaultFrequencyDays,
                ParentIds = f.HierarchyAsChild.Select(h => h.ParentId).ToList(),
                Tier = f.Tier,
            };
        }).ToList();

        var mealEntries = meals.Select(m =>
        {
            mealStats.TryGetValue(m.Id, out var s);
            var components = m.Components
                .Select(c => new ManageFoodsComponent(
                    c.FoodId,
                    c.Food.Name,
                    c.Notes,
                    BuildFoodTags(c.Food)))
                .ToList();
            var unionTags = components.SelectMany(c => c.Tags).Distinct().ToList();
            var allergenCount = components.Count(c =>
                c.Tags.Contains("allergen", StringComparer.OrdinalIgnoreCase));
            return new ManageFoodsEntry
            {
                Id = $"meal:{m.Id}",
                RawId = m.Id,
                IsMeal = true,
                Name = m.Name,
                Notes = m.Notes,
                Tags = unionTags,
                TotalCount = s?.Count ?? 0,
                LastGivenDaysAgo = DaysAgo(s?.LastDate, today),
                IntroducedDaysAgo = DaysAgo(s?.FirstDate, today),
                Components = components,
                AllergenComponentCount = allergenCount,
            };
        }).ToList();

        return new ManageFoodsSnapshot(foodEntries, mealEntries);
    }

    /// <summary>
    /// Returns the food's own tags PLUS every tag inherited from its
    /// ancestor foods via the SolidFoodHierarchy DAG. Walks up parents
    /// breadth-first with a visited set to handle multi-parent / cyclic
    /// graphs safely.
    /// </summary>
    private static IReadOnlyList<string> InheritedTags(
        SolidFood food,
        Dictionary<int, SolidFood> foodById,
        Dictionary<int, IReadOnlyList<string>> ownTags)
    {
        var collected = new HashSet<string>(ownTags[food.Id], StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<int> { food.Id };
        var queue = new Queue<int>(food.HierarchyAsChild.Select(h => h.ParentId));
        while (queue.Count > 0)
        {
            var parentId = queue.Dequeue();
            if (!visited.Add(parentId)) continue;
            if (!foodById.TryGetValue(parentId, out var parent)) continue;
            if (ownTags.TryGetValue(parentId, out var parentTags))
            {
                foreach (var t in parentTags) collected.Add(t);
            }
            foreach (var h in parent.HierarchyAsChild) queue.Enqueue(h.ParentId);
        }
        return collected.ToList();
    }

    /// <summary>
    /// Maps a food's FoodClassification entries into the tag vocabulary the UI
    /// uses for filtering and colouring. Classification names are matched
    /// case-insensitively; allergen-tagged foods always get the "allergen" tag
    /// in addition to any other matches.
    /// </summary>
    private static IReadOnlyList<string> BuildFoodTags(SolidFood food)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in food.Classifications)
        {
            var name = (c.Name ?? string.Empty).Trim().ToLowerInvariant();
            switch (name)
            {
                case "allergen":   tags.Add("allergen"); break;
                case "dairy":      tags.Add("dairy"); break;
                case "fruit":      tags.Add("fruit"); break;
                case "vegetable":
                case "veg":        tags.Add("vegetable"); break;
                case "grain":      tags.Add("grain"); break;
                case "protein":    tags.Add("protein"); break;
                case "iron-rich":
                case "iron rich":  tags.Add("iron-rich"); break;
                case "reactive":   tags.Add("reactive"); break;
                default:           /* unknown classification — not surfaced as a chip */ break;
            }
        }
        return tags.ToList();
    }
}

public sealed record ManageFoodsSnapshot(IReadOnlyList<ManageFoodsEntry> Foods, IReadOnlyList<ManageFoodsEntry> Meals)
{
    public IEnumerable<ManageFoodsEntry> AllEntries() => Foods.Concat(Meals);
}
