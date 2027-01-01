using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.Server.Cooking;

/// <summary>An appliance at a heat, for a meal, while it's wanted.</summary>
/// <param name="Ahead">The meal is cooked ahead of the day it's eaten.</param>
public sealed record HeatWanted(Guid Meal, bool Ahead, string Dish, Appliance Appliance, int Celsius, DateTimeOffset From, DateTimeOffset To);

/// <summary>Two meals that want the same appliance at different heats at once.</summary>
public sealed record HeatsApart(HeatWanted First, HeatWanted Second);

/// <summary>A recipe cooked ahead of the day it's eaten (ADR-0019), and what's cooked beside it. Pure.</summary>
public static class CookedAhead
{
    /// <summary>
    /// The recipe as it's cooked ahead: a long wait after all its cooking ("bake it, then overnight in the fridge") is the wait for the day it's eaten, so the whole of it is done on the day
    /// chosen. Waits before there's still something to cook stay. What's cooked last is its last step with an appliance or the roast guide, else its last with a time.
    /// Mirrored in <c>js/cook-calc.js</c> (<c>cookedAhead</c>): change both together.
    /// </summary>
    public static Recipe Of(Recipe recipe)
    {
        if (!LongWait.Splits(recipe)) return recipe;
        var steps = recipe.Method.ToList();
        var last = steps.FindLastIndex(s => s.Appliance != Appliance.Unspecified || s.Timing?.Kind == StepTimingKind.RoastGuide);
        if (last < 0) last = steps.FindLastIndex(s => s.Timing?.Kind is StepTimingKind.Fixed or StepTimingKind.PerKg);
        if (last < 0 || !steps.Skip(last + 1).Any(s => s.Timing?.Kind == StepTimingKind.LongWait)) return recipe;
        var ahead = recipe.Clone();
        foreach (var step in ahead.Method.Skip(last + 1).Where(s => s.Timing?.Kind == StepTimingKind.LongWait)) step.Timing = new StepTiming { Kind = StepTimingKind.None };
        return ahead;
    }

    /// <summary>The first time each two meals, one of them cooked ahead, want an appliance at two heats at once. In the order given.</summary>
    public static IReadOnlyList<HeatsApart> Clashes(IReadOnlyList<HeatWanted> wanted)
    {
        var found = new List<HeatsApart>();
        for (var i = 0; i < wanted.Count; i++)
        {
            foreach (var b in wanted.Skip(i + 1))
            {
                var a = wanted[i];
                if (a.Meal == b.Meal || !(a.Ahead || b.Ahead) || a.Appliance != b.Appliance || a.Celsius == b.Celsius || a.From >= b.To || b.From >= a.To) continue;
                if (found.Exists(f => f.First.Appliance == a.Appliance && ((f.First.Meal == a.Meal && f.Second.Meal == b.Meal) || (f.First.Meal == b.Meal && f.Second.Meal == a.Meal)))) continue;
                found.Add(new HeatsApart(a, b));
            }
        }

        return found;
    }

    /// <summary>"Zucchini Quiche wants the oven at 200 °C and Roast lamb wants it at 180 °C, both about 4:30 pm."</summary>
    public static string Words(HeatsApart clash, TimeZoneInfo zone) =>
        $"{clash.First.Dish} wants the {(clash.First.Appliance == Appliance.AirFryer ? "air fryer" : "oven")} at {clash.First.Celsius} °C and {clash.Second.Dish} wants it at {clash.Second.Celsius} °C, both about {Web.CookPlanText.Clock(clash.First.From > clash.Second.From ? clash.First.From : clash.Second.From, zone)}.";
}
