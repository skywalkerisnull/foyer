using System.Text.RegularExpressions;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.Server.Cooking;

/// <summary>One kind of pizza to cook, its toppings for one at <paramref name="WrittenMm"/>.</summary>
public sealed record PizzaKind(string Name, int Count, int WrittenMm, IReadOnlyList<Ingredient> Toppings);

/// <summary>What a planned meal is, as far as cooking it goes: its several, each with its own, and what's for everyone.</summary>
/// <param name="SizeMm">A pizza's size; 0 for several that have none; null for an ordinary meal.</param>
/// <param name="Title">What the meal is called, for its own recipe; empty to go by the recipe's title.</param>
/// <param name="Each">What one of several is called when it isn't a pizza: "burger".</param>
/// <param name="Own">The recipe cooked is the meal's own base, made for how many there are. Otherwise it's one of its dishes, made for who's eating.</param>
/// <param name="Eating">How many the lines for everyone are for; 0 goes by the servings cooked.</param>
public sealed record MealToCook(int? SizeMm, IReadOnlyList<PizzaKind> Kinds, IReadOnlyList<Ingredient> Lines, string Title, string Each, bool Own, int Eating = 0)
{
    /// <summary>Nothing of its own: the recipe is cooked as it is.</summary>
    public bool IsPlain => SizeMm is null && Lines.Count == 0;

    public static MealToCook Of(Data.MealEntryEntity entry, int eating = 0) => new(entry.PizzaMm, KindsOf(entry.Pizzas), LinesOf(entry.Lines), PizzaRules.TitleOf(entry), entry.Each, entry.RecipeId is not null, eating);

    public static MealToCook Of(Data.CookSessionEntity cook) => new(cook.PizzaMm, KindsOf(cook.Pizzas), LinesOf(cook.Lines), cook.MealName.Length > 0 ? cook.MealName : PizzaRules.Title, cook.Each,
        cook.RecipeServings is null, cook.LinesFor > 0 ? cook.LinesFor : cook.Servings + cook.LaterServings);

    private static List<PizzaKind> KindsOf(IEnumerable<Data.PizzaEntity> pizzas) => [.. pizzas.OrderBy(p => p.Position).Select(p => new PizzaKind(p.Name, p.Count, p.WrittenMm, [.. PizzaRules.ToToppings(p)]))];
    private static List<Ingredient> LinesOf(IEnumerable<Data.MealLineEntity> lines) => [.. lines.OrderBy(l => l.Position).Select(l => MealLines.ToLine(l)).Where(l => !MealLines.IsDish(l))];
}

/// <summary>How many a planned meal is cooked for. Pure; <c>cookedFor</c> in <c>js/cook-calc.js</c> has a copy: change both together.</summary>
public static class CookedFor
{
    /// <summary>A dish cooked as the main of a meal that's only a name: its own servings, else the meal's, its own extra to freeze and its own leftovers.</summary>
    public static int Dish(int? own, int eating, int extra, int later) => Math.Clamp((own ?? eating) + extra + later, 1, 100);

    /// <summary>What's for everyone: the servings asked for, or who's eating when the recipe is only made in whole batches, and the meal's leftovers. Not what's frozen.</summary>
    public static int Lines(int asked, bool byBatch, int eaters, int later) => Math.Clamp((asked > 0 && !byBatch ? asked : eaters) + later, 1, 100);
}

/// <summary>
/// A meal's recipe as it's cooked (ADR-0016, ADR-0017): its steps as they are, and a few of Mise's own around them. A pizza meal's dough is made for the area of the
/// pizzas, with a step to get the toppings ready and, when any has one, a step for the garnish once they're baked. Other several are put together at the end. What's for
/// everyone is got ready before the last step, or set out at the end for them to help themselves. Pure; <c>js/cook-calc.js</c> has a copy: change both together.
/// </summary>
/// <param name="Added">The steps put in (0-based, as they now are), in order. A step that isn't there is -1 below.</param>
/// <param name="TopStep">The step the pizzas are topped in: the last, up to the last bake, that says so, else that bake. For other several, the step put in to make them up.</param>
public sealed partial record PizzaCook(MealToCook Meal, IReadOnlyList<int> Added, int ReadyStep, int TopStep, int GarnishStep, int SetOutStep)
{
    public const string ReadyText = "Get the toppings ready.";
    public const string GarnishText = "Out of the oven, put on what goes on last.";
    public const string RestText = "Get the rest ready.";
    public const string FinishText = "Finish it with what goes on last.";
    public const string SetOutText = "Put everything on the table, and everyone makes their own.";

    public int? SizeMm => Meal.SizeMm;
    public IReadOnlyList<PizzaKind> Kinds => Meal.Kinds;
    public int Made => Kinds.Sum(k => k.Count);

    /// <summary>The recipe's own number for a step of the plan (both 1-based); 0 for one put in.</summary>
    public int Own(int number) => Added.Contains(number - 1) ? 0 : number - Added.Count(a => a < number - 1);

    /// <summary>What to cook <paramref name="input"/>'s dough as these pizzas is worked out from.</summary>
    public static CookPlanInput Of(CookPlanInput input, int sizeMm, IReadOnlyList<PizzaKind> kinds) => Of(input, new MealToCook(sizeMm, kinds, [], PizzaRules.Title, "", true));

    /// <summary>What to cook <paramref name="input"/>'s recipe as this meal is worked out from; <paramref name="input"/> itself when the meal is only the recipe.</summary>
    public static CookPlanInput Of(CookPlanInput input, MealToCook meal)
    {
        if (meal.IsPlain) return input;
        var recipe = input.Recipe.Clone();
        if (meal.SizeMm is not null && meal.Own) recipe.Title = meal.Title;
        var method = recipe.Method;
        int ready = -1, top = -1, garnish = -1, setOut = -1;
        if (meal.SizeMm > 0)
        {
            var (at, bake) = TopOf(method);
            ready = Put(at, ReadyText);
            top = at + 1 < method.Count ? at + 1 : -1;
            if (meal.Kinds.Any(k => k.Toppings.Any(MealLines.IsGarnish)) || meal.Lines.Any(MealLines.IsGarnish)) garnish = Put(Math.Min(bake + 2, method.Count), GarnishText);
        }
        else
        {
            // Before the last thing done, when there's one after the last long wait.
            if (meal.SizeMm is not null || meal.Lines.Any(l => !MealLines.IsGarnish(l) && !MealLines.AtTable(l)))
                ready = Put(method.Count > 0 && LongWait.Of(method[^1].Timing) is null ? method.Count - 1 : method.Count, RestText);
            if (meal.SizeMm is not null) top = Put(method.Count, $"Put each {PizzaRules.One(meal.Each)} together.");
            if (meal.Lines.Any(l => MealLines.IsGarnish(l) && !MealLines.AtTable(l))) garnish = Put(method.Count, FinishText);
        }

        if (meal.Lines.Any(MealLines.AtTable)) setOut = Put(method.Count, SetOutText);
        List<int> added = [.. new[] { ready, meal.SizeMm > 0 ? -1 : top, garnish, setOut }.Where(a => a >= 0).Order()];
        return input with { Recipe = recipe, Pizza = new PizzaCook(meal, added, ready, top, garnish, setOut) };

        int Put(int at, string text)
        {
            method.Insert(at, new RecipeStep { Text = text, ShownText = text, Timing = new StepTiming { Kind = StepTimingKind.None } });
            return at;
        }
    }

    // Where they're topped, and the last bake (which is that step when nothing says otherwise).
    private static (int Top, int Bake) TopOf(IReadOnlyList<RecipeStep> method)
    {
        // What comes after the last long wait: the toppings are never for an earlier day.
        var first = 0;
        for (var i = 0; i < method.Count; i++) if (LongWait.Of(method[i].Timing) is not null) first = i + 1;
        var bake = -1;
        for (var i = first; i < method.Count; i++) if (method[i].Appliance != Appliance.Unspecified || (bake >= 0 && BakesNow(method[i]))) bake = i;
        for (var i = method.Count - 1; bake < 0 && i >= first; i--) if (Bakes().IsMatch(method[i].Text)) bake = i;
        if (bake < 0) bake = Math.Max(first, method.Count - 1);
        for (var i = Math.Min(bake, method.Count - 1); i >= first; i--) if (Tops().IsMatch(method[i].Text)) return (i, bake);
        return (bake, bake);
    }

    // After a step that names the oven (often only to heat it), one that bakes without naming it. What's done once they're out, or to what's cooked, doesn't.
    private static bool BakesNow(RecipeStep step) => step.Timing is { Kind: StepTimingKind.RoastGuide, RoastStage: RoastStage.Oven } || BakeIt().IsMatch(step.Text) || (step.Timing is { Minutes: > 0 } && InTheOven().IsMatch(step.Text));

    /// <summary>
    /// Puts the toppings after the recipe's ingredients, a line for each on each kind, and what's for everyone after those. One that's a dish of its own is said in
    /// what goes on each, and isn't got out.
    /// </summary>
    public void AddTo(CookPlan plan, bool inches, int servings)
    {
        if (SizeMm is { } size)
        {
            (plan.PizzaMm, plan.PizzaSize, plan.PizzaWord) = (size, size > 0 ? PizzaSize.Both(size, inches) : "", Meal.Each.Length == 0 ? "" : Made == 1 ? PizzaRules.One(Meal.Each) : PizzaRules.Many(Meal.Each));
            foreach (var kind in Kinds)
            {
                // Only a pizza's garnish waits for the oven; the others are put together all at once.
                bool Last(Ingredient t) => size > 0 && MealLines.IsGarnish(t);
                List<Ingredient> first = [.. kind.Toppings.Where(t => !Last(t))], last = [.. kind.Toppings.Where(Last)];
                List<Ingredient> out1 = [.. first.Where(t => !MealLines.IsDish(t))], out2 = [.. last.Where(t => !MealLines.IsDish(t))];
                var pizza = new CookPlanPizza { Name = kind.Name, Count = kind.Count, FirstIngredient = plan.Ingredients.Count, IngredientCount = out1.Count + out2.Count, GarnishCount = out2.Count };
                pizza.Each.AddRange(PizzaAmounts.Toppings(first, kind.WrittenMm, size, 1));
                pizza.Garnish.AddRange(PizzaAmounts.Toppings(last, kind.WrittenMm, size, 1));
                plan.Ingredients.AddRange(PizzaAmounts.Toppings([.. out1, .. out2], kind.WrittenMm, size, kind.Count));
                plan.Pizzas.Add(pizza);
                plan.Steps[ReadyStep].IngredientIndexes.AddRange(Enumerable.Range(pizza.FirstIngredient, out1.Count));
                if (out2.Count > 0) plan.Steps[GarnishStep].IngredientIndexes.AddRange(Enumerable.Range(pizza.FirstIngredient + out1.Count, out2.Count));
            }
        }

        var times = SizeMm is not null ? Math.Max(1, Made) : Meal.Eating > 0 ? Meal.Eating : Math.Max(1, servings);
        (plan.MealLinesFirst, plan.MealLinesCount) = (Meal.Lines.Count > 0 ? plan.Ingredients.Count : 0, Meal.Lines.Count);
        foreach (var line in Meal.Lines)
        {
            var step = MealLines.AtTable(line) ? SetOutStep : MealLines.IsGarnish(line) && GarnishStep >= 0 ? GarnishStep : ReadyStep;
            plan.Steps[step].IngredientIndexes.Add(plan.Ingredients.Count);
            plan.Ingredients.Add(Recipes.AmountText.Scaled(line, times));
        }

        void Is(int step, PizzaStep kind) { if (step >= 0) plan.Steps[step].PizzaStep = kind; }
        Is(ReadyStep, PizzaStep.GetReady);
        Is(TopStep, PizzaStep.Top);
        Is(GarnishStep, PizzaStep.Garnish);
        Is(SetOutStep, PizzaStep.SetOut);
    }

    [GeneratedRegex(@"\b(?:bake|baked|baking|cook|cooked|grill|oven|barbecue)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bakes();

    [GeneratedRegex(@"\b(?:bake|grill|barbecue|cook)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BakeIt();

    [GeneratedRegex(@"\b(?:in|into|to) (?:the|a|your) (?:\w+ )?oven\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InTheOven();

    [GeneratedRegex(@"\b(?:toppings?|topped|top (?:it|them|each|the|with|your|and))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tops();
}
