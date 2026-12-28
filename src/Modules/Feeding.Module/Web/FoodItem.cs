using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>A food, or a meal, as something to look through and choose from.</summary>
/// <param name="Allergens">Those it's made from, by name, deleted ones too. Not itself.</param>
/// <param name="Allergen">It is one, or has one in it.</param>
/// <param name="Kinds">Its own, and then those of what it's made from.</param>
/// <param name="Last">When it was last given, YYYY-MM-DD. <paramref name="Had"/> counts what's made from it too.</param>
/// <param name="Every">How often it's meant to be given, in days. Not said of what's been reacted to.</param>
public sealed record FoodItem(int Id, string Name, FoodState State, bool Allergen, bool Itself, IReadOnlyList<string> Allergens, IReadOnlyList<int> Kinds, int Times, string Last, string Had, int? Every, FoodTier Tier, Meal? Meal)
{
    /// <summary>One, and what's made with it.</summary>
    public sealed record Branch(FoodItem Item, IReadOnlyList<Branch> Under)
    {
        public IEnumerable<string> Names => Under.SelectMany(b => b.Names).Prepend(Item.Finds);
    }

    /// <summary>It's called after something that's been reacted to, though nobody said it's made from that.</summary>
    public bool Named { get; init; }
    /// <summary>It's in something that's been reacted to, which may have been to this. Until someone knows, it isn't offered in a press.</summary>
    public bool Within { get; init; }
    /// <summary>Nothing here may suggest giving it.</summary>
    public bool Reacted => State == FoodState.Reacted || Named;

    public string Key => Meal is null ? $"food-{Id}" : $"meal-{Id}";
    public bool Due => State is FoodState.Overdue or FoodState.Due or FoodState.DueSoon;
    /// <summary>What wants doing first.</summary>
    public int Urgency => State switch { FoodState.Overdue => 0, FoodState.Due => 1, FoodState.DueSoon => 2, FoodState.NotYet => 3, FoodState.Fine => 4, _ => 5 };
    /// <summary>What it's found by: a meal, by what's in it too.</summary>
    public string Finds => Meal is null ? Name : $"{Name} {Inside}";
    public string Inside => string.Join(", ", Meal?.Foods.Select(f => f.Name) ?? []);
    public string Often => Every switch { null => "", 0 => "once only", 1 => "every day", var days => $"every {days} days" };

    /// <summary>What it says of allergens, or nothing.</summary>
    public string Marked => (Itself, Allergens.Count > 0) switch { (true, true) => $"Allergen, has {Words.And(Allergens)}", (true, _) => "Allergen", (_, true) => $"Has {Words.And(Allergens)}", _ => "" };

    /// <summary>When it was last had, in words, or nothing for never.</summary>
    public string When(Household home) => Words.List(Last.Length > 0 ? $"last {home.Day(Last)}" : "", InOthers(home));
    /// <summary>When it was had in something made from it, if that's later than by itself: it's why it isn't due.</summary>
    public string InOthers(Household home) => string.CompareOrdinal(Had, Last) > 0 ? $"in other foods {home.Day(Had)}" : "";

    public static IReadOnlyList<FoodItem> Of(IReadOnlyList<Food> foods, IReadOnlyList<Meal> meals)
    {
        var byId = foods.ToDictionary(f => f.Id);
        var reacted = foods.Where(f => f.State == FoodState.Reacted || f.NamedReacted).Select(f => f.Id).ToHashSet();
        var within = Above(reacted, byId).Select(f => f.Id).Where(id => !reacted.Contains(id)).ToHashSet();
        return
        [
            .. foods.Select(f =>
            {
                var above = Above([f.Id], byId).Skip(1).ToList();
                return new FoodItem(f.Id, f.Name, f.State, f.Allergen || f.MadeFromAllergens.Count > 0, f.Allergen, f.MadeFromAllergens, [.. above.Prepend(f).SelectMany(a => a.KindIds).Distinct()], f.TimesGiven, f.LastGiven,
                    f.LastHad, f.HasUsualEveryDays && f.State != FoodState.Reacted ? f.UsualEveryDays : null, f.Tier, null) { Named = f.NamedReacted, Within = within.Contains(f.Id) };
            }),
            .. meals.Select(m =>
            {
                var inside = Above(m.Foods.Select(f => f.FoodId), byId).ToList();
                var from = m.Foods.SelectMany(f => f.Allergens).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var state = m.Reacted ? FoodState.Reacted : m.TimesGiven == 0 ? FoodState.NotYet : FoodState.Fine;
                return new FoodItem(m.Id, m.Name, state, from.Count > 0, false, from, [.. inside.SelectMany(f => f.KindIds).Distinct()], m.TimesGiven, m.LastGiven, m.LastGiven, null, FoodTier.Food, m) { Named = m.NamedReacted, Within = !m.Reacted && !m.NamedReacted && m.Foods.Any(f => within.Contains(f.FoodId)) };
            }),
        ];
    }

    /// <summary>These, and everything they're made from, each once.</summary>
    private static IEnumerable<Food> Above(IEnumerable<int> ids, Dictionary<int, Food> byId)
    {
        var (seen, next) = (new HashSet<int>(), new Queue<int>(ids));
        while (next.TryDequeue(out var id))
        {
            if (!seen.Add(id) || !byId.TryGetValue(id, out var food)) continue;
            yield return food;
            foreach (var from in food.MadeFrom) next.Enqueue(from);
        }
    }

    /// <summary>
    /// What's made from what: each food that isn't made from another, with all that is made with it, down to the meals. One made from two is under both.
    /// A branch is there when anything on it is <paramref name="wanted"/>.
    /// </summary>
    public static IReadOnlyList<Branch> Tree(IReadOnlyList<Food> foods, IReadOnlyList<FoodItem> items, Func<FoodItem, bool> wanted)
    {
        var byKey = items.ToDictionary(i => i.Key);
        var made = foods.SelectMany(f => f.MadeFrom.Select(from => (from, Item: byKey[$"food-{f.Id}"]))).ToLookup(x => x.from, x => x.Item);
        var meals = items.Where(i => i.Meal is not null).SelectMany(i => i.Meal!.Foods.Select(f => (f.FoodId, Item: i))).ToLookup(x => x.FoodId, x => x.Item);
        var seen = new HashSet<string>();
        List<Branch> roots = [];
        // Two each made from the other have no top, so whatever wasn't reached starts one of its own.
        foreach (var top in foods.OrderBy(f => f.MadeFrom.Count > 0).Select(f => byKey[$"food-{f.Id}"]))
            if (!seen.Contains(top.Key) && Grow(top, []) is { } branch) roots.Add(branch);
        // And a meal whose foods have all been deleted.
        roots.AddRange(items.Where(i => i.Meal is not null && !seen.Contains(i.Key)).Select(i => Grow(i, [])).OfType<Branch>());
        return roots;

        Branch? Grow(FoodItem item, IReadOnlyList<string> path)
        {
            seen.Add(item.Key);
            IReadOnlyList<string> on = [.. path, item.Key];
            List<Branch> under = item.Meal is not null ? [] : [.. made[item.Id].Concat(meals[item.Id]).Where(i => !on.Contains(i.Key)).Select(i => Grow(i, on)).OfType<Branch>()];
            return under.Count > 0 || wanted(item) ? new(item, under) : null;
        }
    }
}
