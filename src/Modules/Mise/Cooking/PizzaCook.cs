using System.Text.RegularExpressions;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.Server.Cooking;

/// <summary>One kind of pizza to cook, its toppings for one at <paramref name="WrittenMm"/>.</summary>
public sealed record PizzaKind(string Name, int Count, int WrittenMm, IReadOnlyList<Ingredient> Toppings);

/// <summary>
/// A pizza meal's dough as it's cooked (ADR-0016): the recipe's steps as they are, for the area of the pizzas made, and one more to get the toppings ready.
/// Pure; <c>js/cook-calc.js</c> has a copy: change both together.
/// </summary>
/// <param name="ReadyStep">The step put in (0-based).</param>
/// <param name="TopStep">The step the pizzas are topped in: the last, up to the last bake, that says so, else that bake. Past the end when the recipe has nothing left after its wait.</param>
public sealed partial record PizzaCook(int SizeMm, IReadOnlyList<PizzaKind> Kinds, int ReadyStep, int TopStep)
{
    public const string ReadyText = "Get the toppings ready.";

    public int Made => Kinds.Sum(k => k.Count);

    /// <summary>What to cook <paramref name="input"/>'s dough as these pizzas is worked out from.</summary>
    public static CookPlanInput Of(CookPlanInput input, int sizeMm, IReadOnlyList<PizzaKind> kinds)
    {
        var recipe = input.Recipe.Clone();
        recipe.Title = PizzaRules.Title;
        var at = TopOf(recipe.Method);
        recipe.Method.Insert(at, new RecipeStep { Text = ReadyText, ShownText = ReadyText, Timing = new StepTiming { Kind = StepTimingKind.None } });
        return input with { Recipe = recipe, Pizza = new PizzaCook(sizeMm, kinds, at, at + 1) };
    }

    /// <summary>As <see cref="Of(CookPlanInput, int, IReadOnlyList{PizzaKind})"/> for a stored meal or cook; <paramref name="input"/> itself when it's no pizza meal.</summary>
    public static CookPlanInput Of(CookPlanInput input, int? sizeMm, IEnumerable<Data.PizzaEntity> pizzas) => sizeMm is not { } mm ? input
        : Of(input, mm, [.. pizzas.OrderBy(p => p.Position).Select(p => new PizzaKind(p.Name, p.Count, p.WrittenMm, [.. PizzaRules.ToToppings(p)]))]);

    private static int TopOf(IReadOnlyList<RecipeStep> method)
    {
        // What comes after the last long wait: the toppings are never for an earlier day.
        var first = 0;
        for (var i = 0; i < method.Count; i++) if (LongWait.Of(method[i].Timing) is not null) first = i + 1;
        var bake = -1;
        for (var i = first; i < method.Count; i++) if (method[i].Appliance != Appliance.Unspecified) bake = i;
        for (var i = method.Count - 1; bake < 0 && i >= first; i--) if (Bakes().IsMatch(method[i].Text)) bake = i;
        if (bake < 0) bake = Math.Max(first, method.Count - 1);
        for (var i = Math.Min(bake, method.Count - 1); i >= first; i--) if (Tops().IsMatch(method[i].Text)) return i;
        return bake;
    }

    /// <summary>Puts the toppings after the dough's ingredients, a line for each on each kind of pizza.</summary>
    public void AddTo(CookPlan plan, bool inches)
    {
        (plan.PizzaMm, plan.PizzaSize) = (SizeMm, PizzaSize.Both(SizeMm, inches));
        foreach (var kind in Kinds)
        {
            var pizza = new CookPlanPizza { Name = kind.Name, Count = kind.Count, FirstIngredient = plan.Ingredients.Count, IngredientCount = kind.Toppings.Count };
            pizza.Each.AddRange(PizzaAmounts.Toppings(kind.Toppings, kind.WrittenMm, SizeMm, 1));
            plan.Ingredients.AddRange(PizzaAmounts.Toppings(kind.Toppings, kind.WrittenMm, SizeMm, kind.Count));
            plan.Pizzas.Add(pizza);
            plan.Steps[ReadyStep].IngredientIndexes.AddRange(Enumerable.Range(pizza.FirstIngredient, pizza.IngredientCount));
        }

        plan.Steps[ReadyStep].PizzaStep = PizzaStep.GetReady;
        if (TopStep < plan.Steps.Count) plan.Steps[TopStep].PizzaStep = PizzaStep.Top;
    }

    [GeneratedRegex(@"\b(?:bake|baked|baking|cook|cooked|grill|oven|barbecue)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bakes();

    [GeneratedRegex(@"\b(?:toppings?|topped|top (?:it|them|each|the|with|your|and))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tops();
}
