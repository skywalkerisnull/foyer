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

    /// <summary>What a meal is called: "Pizza" (or what its saved meal was called), else what it links to, else what it was called when it was added.</summary>
    public static string TitleOf(MealEntryEntity e) => e.PizzaMm is not null ? e.MealName.Length > 0 ? e.MealName : Title
        : e.MealName.Length > 0 && e.Title == e.MealName ? e.MealName : e.Recipe?.Title ?? e.FreezerBatch?.Name ?? e.TakeawayPlace?.Name ?? e.Title;

    /// <summary>What's wrong with a pizza meal's pizzas, or null. <see cref="MealPizza.Each"/> says what they are when they aren't pizzas.</summary>
    public static string? Problem(MealPizza meal)
    {
        var one = One(meal.Each);
        if (meal.Each.Trim().Length > EachMax) return $"Keep what one is called to {EachMax} characters.";
        if (meal.Each.Trim().Length > 0 && meal.SizeMm != 0) return $"Only something round has a size, so a {one} has none.";
        if (meal.SizeMm != 0 && !PizzaSize.IsSize(meal.SizeMm)) return SizeProblem;
        if (meal.Pizzas.Count == 0) return $"Add at least one {one}.";
        if (meal.Pizzas.Count > KindsMax) return $"Keep it to {KindsMax} kinds of {one}.";
        foreach (var pizza in meal.Pizzas)
        {
            if (Problem(pizza.Name, pizza.Toppings, pizza.WrittenMm, one) is { } problem) return problem;
            if (pizza.Count is < 1 or > MadeMax) return $"Say how many of {pizza.Name.Trim()}, 1 to {MadeMax}.";
        }

        if (meal.Pizzas.GroupBy(p => Key(p.Name), StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return $"{twice.First().Name.Trim()} is there twice. Make more of it, or give one another name.";
        var made = meal.Pizzas.Sum(p => p.Count);
        if (made > MadeMax) return $"Keep it to {MadeMax} {Many(one)}.";
        if (meal.HasTonight && meal.Tonight < 0) return "Say how many are for that night, 0 or more.";
        return meal.HasTonight && meal.Tonight > made ? $"You can't eat {meal.Tonight} that night when {Pizzas(made, one)} {(made == 1 ? "is" : "are")} made." : null;
    }

    /// <summary>What's wrong with one pizza's name or toppings, or null.</summary>
    public static string? Problem(string name, IReadOnlyCollection<Ingredient> toppings, int writtenMm, string one = Pizza)
    {
        var called = name.Trim();
        if (called.Length == 0) return $"Give each {one} a name.";
        if (called.Length > NameMax) return $"Keep each {one}'s name to {NameMax} characters.";
        if (writtenMm != 0 && !PizzaSize.IsSize(writtenMm)) return SizeProblem;
        if (toppings.Count > ToppingsMax) return $"Keep {called} to {ToppingsMax} toppings.";
        return MealLines.Problem(toppings) switch
        {
            MealLines.Wrong.Name => $"Every topping of {called} needs a name, under 200 characters.",
            MealLines.Wrong.Amount => $"The amounts of {called}'s toppings must be more than 0.",
            MealLines.Wrong.Part => $"{called} has something in a part we don't know.",
            _ => null,
        };
    }

    public const string Pizza = "pizza";
    public const int EachMax = 30;

    /// <summary>What one is called: "pizza" unless it says.</summary>
    public static string One(string each) => each.Trim() is { Length: > 0 } said ? said : Pizza;

    /// <summary>The word for more than one: "pizzas", "sandwiches", "potatoes", "tacos". Mirrored in <c>js/cook-calc.js</c> only for pizzas: a plan says the rest.</summary>
    public static string Many(string one)
    {
        bool Ends(params ReadOnlySpan<string> with)
        {
            foreach (var end in with) if (one.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        if (Ends("s", "x", "ch", "sh", "ato")) return one + "es";
        return Ends("y") && !Ends("ay", "ey", "oy", "uy") ? one[..^1] + "ies" : one + "s";
    }

    public static string Key(string name) => TakeawayRules.NameKey(name);

    /// <summary>"1 pizza", "6 pizzas"; of anything else, by what one of them is called.</summary>
    public static string Pizzas(int n, string each = "") => $"{n} {(n == 1 ? One(each) : Many(One(each)))}";

    /// <summary>
    /// What's wrong with taking <paramref name="wanted"/> from <paramref name="meal"/>'s pizzas for a later day, or null: no more than are spare, and no more of a kind than there are left of it.
    /// </summary>
    public static string? LeftoversProblem(IReadOnlyCollection<LeftoverPizza> wanted, MealPizza meal)
    {
        var one = One(meal.Each);
        if (wanted.Any(w => w.Count is < 1 or > MadeMax)) return $"Say how many {Many(one)}, 1 to {MadeMax}.";
        var all = wanted.Sum(w => w.Count);
        if (meal.Spare == 0) return meal.PlannedLater > 0 ? $"There's no {one} left over that isn't planned already." : $"There's no {one} left over: make more, or eat fewer that night.";
        if (all > meal.Spare) return $"Only {Pizzas(meal.Spare, one)} left over.";
        foreach (var kind in wanted.Where(w => Key(w.Name).Length > 0).GroupBy(w => Key(w.Name), StringComparer.Ordinal))
        {
            var pizza = meal.Pizzas.FirstOrDefault(p => Key(p.Name) == kind.Key);
            if (pizza is null) return $"There's no {kind.First().Name.Trim()} {one} that night.";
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
        var meal = new MealPizza { SizeMm = size, SizeShown = size > 0 ? PizzaSize.Both(size, inches) : "", Each = e.Each, EachMany = Many(One(e.Each)), DoughTitle = e.Recipe?.Title ?? "", DoughMeasured = e.Recipe is { Bases: > 0, BaseMm: > 0 } };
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
        e.PizzaMm is not null ? [] : e.Pizzas.OrderBy(p => p.Position).Select(p => new LeftoverPizza { Name = p.Name, Count = p.Count, Each = e.Each });

    public static IEnumerable<Ingredient> ToToppings(PizzaEntity pizza) => pizza.Toppings.OrderBy(t => t.Position).Select(t => MealLines.ToLine(t));

    /// <summary>A checked pizza to store, belonging to nothing yet. <paramref name="usualMm"/> is the size its toppings are for when it doesn't say.</summary>
    public static PizzaEntity ToEntity(string name, int count, IEnumerable<Ingredient> toppings, int writtenMm, int usualMm, int position, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(), Position = (short)position, Name = name.Trim(), NameKey = Key(name), Count = count, WrittenMm = writtenMm == 0 ? usualMm : writtenMm, CreatedAt = now,
        Toppings = [.. toppings.Select((t, n) => MealLines.Fill(new PizzaToppingEntity { Name = "" }, t, n))],
    };

    /// <summary>One kept by name, as the API gives it.</summary>
    public static SavedPizza ToSaved(PizzaEntity p, IEnumerable<FavouriteRecipe>? made = null) => new()
    {
        Id = p.Id.ToString(), Name = p.Name, WrittenMm = p.WrittenMm, CreateTime = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(p.CreatedAt), SavedMealId = p.SavedMealId?.ToString() ?? "", Toppings = { ToToppings(p) }, Made = { made ?? [] },
    };

    /// <summary>A copy of a stored pizza, belonging to nothing yet.</summary>
    public static PizzaEntity Copy(PizzaEntity from, DateTimeOffset now, int? count = null) =>
        ToEntity(from.Name, count ?? from.Count, ToToppings(from), from.WrittenMm, from.WrittenMm, from.Position, now);
}
