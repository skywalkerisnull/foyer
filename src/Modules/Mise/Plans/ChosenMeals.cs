using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Plans;

/// <summary>A recipe as far as choosing it for a meal goes.</summary>
public sealed record ChosenRecipe(Guid Id, string Title, int Servings, Course Course, int Bases, decimal MakesQuantity = 0, string MakesUnit = "");

/// <summary>A recipe to cook, or a batch from the freezer, for a meal: its main, or a dish served with it.</summary>
/// <param name="Servings">How many to cook it for, when that's by how much of it is needed; null goes by who's eating.</param>
public sealed record CookedChoice(ChosenRecipe? Recipe, Guid? Batch, string Title, Course Course, int? Servings);

/// <summary>What a choice comes to on the plan (ADR-0017): the meal's own entry, its dishes, and the lines bought for everyone.</summary>
/// <param name="Main">Null for a meal with nothing cooked: it's planned by its name.</param>
public sealed record ChosenPlan(CookedChoice? Main, IReadOnlyList<CookedChoice> Dishes, IReadOnlyList<Ingredient> Lines, MealPizza? Several);

/// <summary>Turns what was chosen for a meal into what's planned, and says what's usual and what's wrong. Pure.</summary>
public static class ChosenMeals
{
    public const int LinesMax = 40;

    /// <summary>What each of several is made on or around. It's made or bought for them: a batch in the freezer is portions of a meal (frozen spare pizzas are their dough's), and is planned as one.</summary>
    public static bool Carries(MealPartKind part) => part is MealPartKind.Base or MealPartKind.Bread or MealPartKind.Main;

    /// <summary>What's ticked to begin with: <paramref name="last"/> time's, when the home likes that, else the usual ones, or nothing but what there's no choice about.</summary>
    /// <param name="ticks">The home's <c>mise.meal_ticks</c>: "usual", "last" or "none".</param>
    /// <param name="count">How many are made when the meal doesn't say.</param>
    public static MealChosen Usual(SavedMeal meal, string ticks, MealChosen? last, int count, int sizeMm)
    {
        if (ticks == "last" && last is not null) return last.Clone();
        var chosen = new MealChosen();
        IEnumerable<Ingredient> Ticked(SavedMealPart part) => part.Choices.Where(c => ticks != "none" ? c.Usual : part.Required && part.Choices.Count == 1).Take(part.PickMany ? LinesMax : 1).Select(c => Line(part, c));
        chosen.Lines.AddRange(meal.Parts.Where(p => meal.Several is null || p.Shared).SelectMany(Ticked));
        if (meal.Several is not { } several) return chosen;

        List<Ingredient> own = [.. meal.Parts.Where(p => !p.Shared).SelectMany(Ticked)];
        // The usual ones may be one of its ready-made kinds, and are then called what it is.
        var named = own.Count == 0 ? null : meal.Kinds.FirstOrDefault(k => SameLines(k.Toppings, own));
        var made = several.Count > 0 ? several.Count : count;
        chosen.Several = new MealPizza { SizeMm = several.Sized ? several.SizeMm > 0 ? several.SizeMm : sizeMm : 0, Each = several.Sized ? "" : PizzaRules.One(EachOf(several)) };
        if (own.Count > 0 || ticks == "usual")
            chosen.Several.Pizzas.Add(new Pizza { Name = named?.Name ?? KindName(meal), Count = Math.Clamp(made, 1, PizzaRules.MadeMax), Toppings = { named is null ? own : named.Toppings.Select(t => t.Clone()) }, WrittenMm = several.Sized ? named?.WrittenMm ?? several.WrittenMm : 0 });
        return chosen;
    }

    /// <summary>What one kind is called when nobody has: "House pizza".</summary>
    public static string KindName(SavedMeal meal) => $"House {PizzaRules.One(EachOf(meal.Several))}";

    /// <summary>What one is called: "pizza" with a size, and "one" when nobody has said.</summary>
    public static string EachOf(MealSeveral? several) => several is null ? "" : several.Each.Trim() is { Length: > 0 } each ? each : several.Sized ? "" : "one";

    /// <summary>A choice as it's chosen: its line, saying the part it's for.</summary>
    public static Ingredient Line(SavedMealPart part, SavedMealChoice choice)
    {
        var line = choice.Line.Clone();
        line.Meal ??= new MealLine();
        (line.Meal.Part, line.Meal.Word, line.Meal.AtTable) = (part.Kind, part.Word, part.AtTable);
        return line;
    }

    /// <summary>Whether they're the same things in the same parts, however much of each.</summary>
    public static bool SameLines(IEnumerable<Ingredient> a, IEnumerable<Ingredient> b) => a.Select(Same).Order(StringComparer.Ordinal).SequenceEqual(b.Select(Same).Order(StringComparer.Ordinal));
    private static string Same(Ingredient line) => $"{(int)PartKinds.Of(line.Meal?.Part ?? 0).Kind}/{ShoppingListBuilder.Key(line.Name)}";

    /// <summary>Whether a line is in a part: of its kind, and of its word when the part has one.</summary>
    public static bool IsIn(Ingredient line, SavedMealPart part) =>
        PartKinds.Of(line.Meal?.Part ?? 0).Kind == PartKinds.Of(part.Kind).Kind && string.Equals((line.Meal?.Word ?? "").Trim(), part.Word.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>What's wrong with a choice, or null. <paramref name="meal"/> is the saved meal it's of, when it's kept: its parts say what has to be there.</summary>
    public static string? Problem(MealChosen chosen, SavedMeal? meal, IReadOnlyDictionary<MealPartKind, string> words)
    {
        if (chosen.Lines.Count > LinesMax) return $"Keep it to {LinesMax} things.";
        switch (MealLines.Problem(chosen.Lines))
        {
            case MealLines.Wrong.Name: return "Everything chosen needs a name, under 200 characters.";
            case MealLines.Wrong.Amount: return "The amounts must be more than 0.";
            case MealLines.Wrong.Part: return "One of those is in a part we don't know.";
        }

        if (chosen.Several is { } several && PizzaRules.Problem(several) is { } problem) return problem;
        if (chosen.Several?.Pizzas.SelectMany(p => p.Toppings).Any(t => t.Meal is { FreezerBatchId.Length: > 0 }) == true) return "Something from the freezer is for the whole meal, not for one of them.";
        if (chosen.Several is { } made && chosen.Lines.FirstOrDefault(l => l.Meal is { FreezerBatchId.Length: > 0 } of && Carries(PartKinds.Of(of.Part).Kind)) is { } frozen)
            return $"The {PizzaRules.Many(PizzaRules.One(made.Each))} can't be made with {frozen.Name.Trim()} from the freezer. Plan that as a freezer meal.";
        if (chosen.Lines.Count == 0 && chosen.Several is null) return "Choose at least one thing.";
        foreach (var part in meal?.Parts ?? [])
        {
            var word = PartKinds.Word(part.Kind, part.Word, words).ToLowerInvariant();
            var forAll = meal!.Several is null || part.Shared;
            IEnumerable<(string Of, int Count)> counts = forAll ? [("", chosen.Lines.Count(l => IsIn(l, part)))]
                : chosen.Several?.Pizzas.Select(p => ($" for {p.Name.Trim()}", p.Toppings.Count(l => IsIn(l, part)))) ?? [];
            foreach (var (of, count) in counts)
            {
                if (part.Required && count == 0) return $"Choose {A(word)}{of}.";
                if (!part.PickMany && count > 1) return $"Choose only one {word}{of}.";
                if (part.PickMany && part.AtLeast > 0 && count < part.AtLeast && (part.Required || count > 0)) return $"Choose at least {part.AtLeast} for {word}{of}.";
                if (part.PickMany && part.AtMost > 0 && count > part.AtMost) return $"Choose at most {part.AtMost} for {word}{of}.";
            }
        }

        return null;
    }

    private static string A(string word) => "aeiou".Contains(word[0]) ? $"an {word}" : $"a {word}";

    /// <summary>What's planned. Call it with a choice <see cref="Problem"/> found nothing wrong with, and every recipe and batch it names.</summary>
    public static (ChosenPlan? Plan, string? Problem) Plan(MealChosen chosen, IReadOnlyDictionary<Guid, ChosenRecipe> recipes, IReadOnlyDictionary<Guid, string> batches)
    {
        var sized = chosen.Several is { Each.Length: 0 };
        var made = chosen.Several?.Pizzas.Sum(p => p.Count) ?? 0;
        var shared = chosen.Lines.Where(MealLines.IsDish).ToList();
        Ingredient? main = null;
        if (sized)
        {
            main = shared.FirstOrDefault(l => RecipeOf(l) is { Bases: > 0 });
            if (main is null) return (null, shared.Any(l => l.Meal.Part == MealPartKind.Base) ? PizzaRules.NotADough : "Choose what goes underneath: a recipe that says what bases it makes.");
        }
        else main = shared.Where(l => chosen.Several is null || Carries(l.Meal.Part)).MinBy(l => Array.IndexOf(MainFirst, l.Meal.Part) is var at and >= 0 ? at : MainFirst.Length);

        var dishes = shared.Where(l => l != main).Select(l => Cooked(l, null)).ToList();
        // What's made for some of them is made once, for all that need it.
        var own = chosen.Several?.Pizzas.SelectMany(p => p.Toppings.Where(MealLines.IsDish).Select(t => (Line: t, Times: p.Count * PizzaAmounts.ToppingScale(chosen.Several.SizeMm, p.WrittenMm), p.Count))) ?? [];
        foreach (var group in own.GroupBy(o => o.Line.Meal.RecipeId, StringComparer.Ordinal))
        {
            if (dishes.Any(d => d.Recipe?.Id.ToString() == group.Key) || RecipeOf(group.First().Line) is not { } recipe) continue;
            dishes.Add(Cooked(group.First().Line, Needed(recipe, [.. group.Select(g => (g.Line, g.Times, g.Count))])));
        }

        // The same recipe twice is one dish.
        dishes = [.. dishes.Where(d => d.Recipe is null || d.Recipe.Id != (main is null ? null : RecipeOf(main)?.Id)).DistinctBy(d => d.Recipe?.Id ?? d.Batch)];
        // Several that share a base cooked for them, one each.
        var mainChoice = main is null ? null : Cooked(main, chosen.Several is null || sized ? null : Math.Clamp(made, 1, 100));
        return (new ChosenPlan(mainChoice, dishes, [.. chosen.Lines.Where(l => !MealLines.IsDish(l))], chosen.Several), null);

        ChosenRecipe? RecipeOf(Ingredient line) => Guid.TryParse(line.Meal.RecipeId, out var id) ? recipes.GetValueOrDefault(id) : null;
        CookedChoice Cooked(Ingredient line, int? servings)
        {
            var course = PartKinds.Of(line.Meal.Part).Course;
            if (Guid.TryParse(line.Meal.FreezerBatchId, out var batch)) return new(null, batch, batches.GetValueOrDefault(batch, line.Name), course, null);
            var recipe = RecipeOf(line)!;
            return new(recipe, null, recipe.Title, line.Meal.Part == MealPartKind.Unspecified && recipe.Course != 0 ? recipe.Course : course, servings);
        }
    }

    private static readonly MealPartKind[] MainFirst = [MealPartKind.Main, MealPartKind.Filling, MealPartKind.Broth, MealPartKind.Base, MealPartKind.Bread, MealPartKind.Sauce, MealPartKind.Topping, MealPartKind.MixIn];

    // To the base of each family; spoons and cups as the amounts on the page are read.
    private static (string Family, decimal Factor)? Measure(string unit) => unit.Trim().ToLowerInvariant() switch
    {
        "mg" => ("g", 0.001m), "g" => ("g", 1m), "kg" => ("g", 1000m),
        "ml" => ("ml", 1m), "l" => ("ml", 1000m), "tsp" => ("ml", 5m), "tbsp" => ("ml", 20m), "cup" => ("ml", 250m),
        _ => null,
    };

    /// <summary>How many servings of a recipe are cooked for what's needed of it: by what it says it makes; a serving for each, when no amount is said; else the recipe once.</summary>
    public static int Needed(ChosenRecipe recipe, IReadOnlyList<(Ingredient Line, double Times, int Count)> wanted)
    {
        if (wanted.All(w => !w.Line.HasQuantity)) return Math.Clamp(wanted.Sum(w => w.Count), 1, 100);
        if (recipe.MakesQuantity > 0 && Measure(recipe.MakesUnit) is var (makes, each))
        {
            decimal needed = 0;
            foreach (var (line, times, _) in wanted)
            {
                if (!line.HasQuantity || Measure(line.Unit) is not var (family, factor) || family != makes) return Math.Clamp(recipe.Servings, 1, 100);
                needed += (decimal)line.Quantity * factor * (decimal)times;
            }

            return (int)Math.Clamp(Math.Ceiling(recipe.Servings * needed / (recipe.MakesQuantity * each)), 1, 100);
        }

        return Math.Clamp(recipe.Servings, 1, 100);
    }
}
