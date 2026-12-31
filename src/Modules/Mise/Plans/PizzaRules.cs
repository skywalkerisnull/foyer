using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>Rules for a pizza meal, its pizzas and those kept by name (ADR-0016). Pure.</summary>
public static class PizzaRules
{
    /// <summary>What a pizza meal is called, whatever its dough is.</summary>
    public const string Title = "Pizza";

    public const int NameMax = 80, KindsMax = 12, MadeMax = 40, ToppingsMax = 30;
    public const string NotADough = "That recipe doesn't say what pizza bases it makes. Edit it, and say so under Advanced.";
    public const string SizeProblem = "Choose a size of 10 to 60 cm (4 to 23½ inches).";

    /// <summary>What a meal is called: "Pizza", else what it links to, else what it was called when it was added.</summary>
    public static string TitleOf(MealEntryEntity e) => e.PizzaMm is not null ? Title : e.Recipe?.Title ?? e.FreezerBatch?.Name ?? e.TakeawayPlace?.Name ?? e.Title;

    /// <summary>What's wrong with a pizza meal's pizzas, or null.</summary>
    public static string? Problem(MealPizza meal)
    {
        if (meal.SizeMm != 0 && !PizzaSize.IsSize(meal.SizeMm)) return SizeProblem;
        if (meal.Pizzas.Count == 0) return "Add at least one pizza.";
        if (meal.Pizzas.Count > KindsMax) return $"Keep it to {KindsMax} kinds of pizza.";
        foreach (var pizza in meal.Pizzas)
        {
            if (Problem(pizza.Name, pizza.Toppings, pizza.WrittenMm) is { } problem) return problem;
            if (pizza.Count is < 1 or > MadeMax) return $"Say how many of {pizza.Name.Trim()}, 1 to {MadeMax}.";
        }

        if (meal.Pizzas.GroupBy(p => Key(p.Name), StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return $"{twice.First().Name.Trim()} is there twice. Make more of it, or give one another name.";
        var made = meal.Pizzas.Sum(p => p.Count);
        if (made > MadeMax) return $"Keep it to {MadeMax} pizzas.";
        if (meal.HasTonight && meal.Tonight < 0) return "Say how many are for that night, 0 or more.";
        return meal.HasTonight && meal.Tonight > made ? $"You can't eat {meal.Tonight} that night when {Pizzas(made)} {(made == 1 ? "is" : "are")} made." : null;
    }

    /// <summary>What's wrong with one pizza's name or toppings, or null.</summary>
    public static string? Problem(string name, IReadOnlyCollection<Ingredient> toppings, int writtenMm)
    {
        var called = name.Trim();
        if (called.Length == 0) return "Give each pizza a name.";
        if (called.Length > NameMax) return $"Keep each pizza's name to {NameMax} characters.";
        if (writtenMm != 0 && !PizzaSize.IsSize(writtenMm)) return SizeProblem;
        if (toppings.Count > ToppingsMax) return $"Keep {called} to {ToppingsMax} toppings.";
        if (toppings.Any(i => string.IsNullOrWhiteSpace(i.Name) || i.Name.Length > 200 || i.Note.Length > 500 || i.OriginalText.Length > 500 || i.Unit.Length > 32))
            return $"Every topping of {called} needs a name, under 200 characters.";
        if (toppings.Any(i => (i.HasQuantity && !(i.Quantity is > 0 and <= 100_000)) || (i.HasSecondQuantity && !(i.HasQuantity && i.SecondQuantity is >= 0.0001 and <= 100_000 && i.SecondUnit.Trim().Length > 0))))
            return $"The amounts of {called}'s toppings must be more than 0.";
        return null;
    }

    public static string Key(string name) => TakeawayRules.NameKey(name);

    public static string Pizzas(int n) => n == 1 ? "1 pizza" : $"{n} pizzas";

    /// <summary>
    /// What's wrong with taking <paramref name="wanted"/> from <paramref name="meal"/>'s pizzas for a later day, or null: no more than are spare, and no more of a kind than there are left of it.
    /// </summary>
    public static string? LeftoversProblem(IReadOnlyCollection<LeftoverPizza> wanted, MealPizza meal)
    {
        if (wanted.Any(w => w.Count is < 1 or > MadeMax)) return $"Say how many pizzas, 1 to {MadeMax}.";
        var all = wanted.Sum(w => w.Count);
        if (meal.Spare == 0) return meal.PlannedLater > 0 ? "There's no pizza left over that isn't planned already." : "There's no pizza left over: make more, or eat fewer that night.";
        if (all > meal.Spare) return $"Only {Pizzas(meal.Spare)} left over.";
        foreach (var kind in wanted.Where(w => Key(w.Name).Length > 0).GroupBy(w => Key(w.Name), StringComparer.Ordinal))
        {
            var pizza = meal.Pizzas.FirstOrDefault(p => Key(p.Name) == kind.Key);
            if (pizza is null) return $"There's no {kind.First().Name.Trim()} pizza that night.";
            if (kind.Sum(k => k.Count) > pizza.Left) return pizza.Left == 0 ? $"No {pizza.Name} is left." : $"Only {pizza.Left} of {pizza.Name} left.";
        }

        return null;
    }

    /// <summary>A pizza meal as the API gives it; null for any other. Its <c>Pizzas</c>, their toppings and <c>Recipe</c> should be loaded.</summary>
    /// <param name="servings">What who's eating works out to.</param>
    /// <param name="later">The leftovers planned from it.</param>
    /// <param name="usualMm">The home's usual size.</param>
    public static MealPizza? ToContract(MealEntryEntity e, int servings, IEnumerable<LeftoversUse> later, int usualMm, bool inches)
    {
        if (e.PizzaMm is not { } size) return null;
        var meal = new MealPizza { SizeMm = size, SizeShown = PizzaSize.Both(size, inches), DoughTitle = e.Recipe?.Title ?? "", DoughMeasured = e.Recipe is { Bases: > 0, BaseMm: > 0 } };
        if (e.PizzasTonight is { } said) meal.Tonight = said;
        var taken = later.SelectMany(l => l.Pizzas).ToList();
        foreach (var pizza in e.Pizzas.OrderBy(p => p.Position))
        {
            var kind = new Pizza { Name = pizza.Name, Count = pizza.Count, WrittenMm = pizza.WrittenMm, Left = Math.Max(0, pizza.Count - taken.Where(t => Key(t.Name) == pizza.NameKey).Sum(t => t.Count)) };
            kind.Toppings.AddRange(ToToppings(pizza));
            meal.Pizzas.Add(kind);
        }

        meal.Made = meal.Pizzas.Sum(p => p.Count);
        meal.EatenTonight = Math.Min(e.PizzasTonight ?? PizzaAmounts.Tonight(servings, meal.Made, size, usualMm), meal.Made);
        // Those frozen when it was cooked are spoken for too.
        meal.PlannedLater = taken.Sum(t => t.Count) + e.ExtraToFreeze;
        meal.Spare = Math.Max(0, meal.Made - meal.EatenTonight - meal.PlannedLater);
        meal.Short = Math.Max(0, meal.EatenTonight + meal.PlannedLater - meal.Made);
        return meal;
    }

    /// <summary>Which pizzas a leftovers meal is.</summary>
    public static IEnumerable<LeftoverPizza> Leftovers(MealEntryEntity e) =>
        e.PizzaMm is not null ? [] : e.Pizzas.OrderBy(p => p.Position).Select(p => new LeftoverPizza { Name = p.Name, Count = p.Count });

    public static IEnumerable<Ingredient> ToToppings(PizzaEntity pizza) => pizza.Toppings.OrderBy(t => t.Position).Select(t =>
    {
        var line = new Ingredient { Unit = t.Unit, Name = t.Name, Note = t.Note, OriginalText = t.OriginalText, SecondUnit = t.SecondUnit };
        if (t.Quantity is { } quantity) line.Quantity = (double)quantity;
        if (t.SecondQuantity is { } second) line.SecondQuantity = (double)second;
        return line;
    });

    /// <summary>A checked pizza to store, belonging to nothing yet. <paramref name="usualMm"/> is the size its toppings are for when it doesn't say.</summary>
    public static PizzaEntity ToEntity(string name, int count, IEnumerable<Ingredient> toppings, int writtenMm, int usualMm, int position, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(), Position = (short)position, Name = name.Trim(), NameKey = Key(name), Count = count, WrittenMm = writtenMm == 0 ? usualMm : writtenMm, CreatedAt = now,
        Toppings = [.. toppings.Select((t, n) => new PizzaToppingEntity
        {
            Position = n, Quantity = t.HasQuantity ? Math.Round((decimal)t.Quantity, 4) : null, Unit = t.Unit.Trim(), Name = t.Name.Trim(), Note = t.Note.Trim(), OriginalText = t.OriginalText.Trim(),
            SecondQuantity = t.HasSecondQuantity ? Math.Round((decimal)t.SecondQuantity, 4) : null, SecondUnit = t.HasSecondQuantity ? t.SecondUnit.Trim() : "",
        })],
    };

    /// <summary>A copy of a stored pizza, belonging to nothing yet.</summary>
    public static PizzaEntity Copy(PizzaEntity from, DateTimeOffset now, int? count = null) =>
        ToEntity(from.Name, count ?? from.Count, ToToppings(from), from.WrittenMm, from.WrittenMm, from.Position, now);
}
