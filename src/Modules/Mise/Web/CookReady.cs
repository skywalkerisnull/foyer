using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Web.Components.Ui;

namespace Mise.Server.Web;

/// <summary>One thing to get ready: what it's about, and the words.</summary>
public sealed record ReadyItem(IconName Icon, string Text);

/// <summary>"Get ready" for the next step (ADR-0014): what of it can be done before it starts. Pure, and only what the step or the plan already says.</summary>
public static class CookReady
{
    /// <summary>Nothing for a step that's done, or on the far side of a long wait.</summary>
    public static IReadOnlyList<ReadyItem> For(CookSessionModel model, CookStep next)
    {
        if (next.DoneByPersonId.Length > 0 || (model.Current is { } current && current.Part != next.Part)) return [];
        var items = new List<ReadyItem>();
        if (Heat(model.Plan, next, model.Now, model.Zone) is { } heat) items.Add(new(IconName.Flame, heat));

        var uses = next.IngredientIndexes.Where(i => i >= 0 && i < model.Plan.Ingredients.Count).ToList();
        var left = uses.Where(i => !model.IsTicked(i)).Select(i => CookText.IngredientLine(model.Plan.Ingredients[i])).ToList();
        if (left.Count > 0) items.Add(new(IconName.Pantry, $"Get out {string.Join("; ", left)}"));
        else if (uses.Count > 0) items.Add(new(IconName.Check, "Its ingredients are ticked off"));
        return items;
    }

    /// <summary>"Starts 5:38 pm"; "Planned for 5:20 pm" once that's past.</summary>
    public static string When(CookPlan plan, CookStep step, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (step.StartTime is null) return "";
        var at = step.StartTime.ToDateTimeOffset();
        return $"{(at > now ? "Starts" : "Planned for")} {WaitText.When(at, zone, plan)}";
    }

    /// <summary>What the step wants of the oven or air fryer. One to turn on says when; a change to one that's in use waits for the step.</summary>
    private static string? Heat(CookPlan plan, CookStep next, DateTimeOffset now, TimeZoneInfo zone)
    {
        var start = next.StartTime?.ToDateTimeOffset();
        if (plan.Heat.FirstOrDefault(h => h.Celsius > 0 && h.Time.ToDateTimeOffset().AddMinutes(h.HeatMinutes) == start && (next.Dish.Length == 0 || h.Dish == next.Dish)
            && (next.Appliance == Appliance.Unspecified ? next.Timing?.Kind == StepTimingKind.RoastGuide : h.Appliance == next.Appliance)) is { } change)
        {
            return change.FromCelsius > 0 ? $"{CookPlanText.HeatTitle(change)} when it starts" : TurnOn(CookPlanText.HeatTitle(change), change.Time.ToDateTimeOffset(), change.HeatMinutes, now, zone);
        }

        // The main roast's own timeline says when its oven goes on.
        if (next.Timing is { Kind: StepTimingKind.RoastGuide, RoastStage: RoastStage.Oven or RoastStage.Unspecified } && (plan.Dishes.Count == 0 || plan.Dishes[0].Title == next.Dish)
            && plan.Roast?.Steps.FirstOrDefault(s => s.Kind == RoastStepKind.Preheat) is { StartTime: not null } preheat)
        {
            return TurnOn(preheat.Label.Replace("°C", " °C", StringComparison.Ordinal), preheat.StartTime.ToDateTimeOffset(), preheat.Minutes, now, zone);
        }

        if (next.Appliance == Appliance.Unspecified) return null;
        var name = next.Appliance == Appliance.AirFryer ? "air fryer" : "oven";
        if (plan.Clashes.FirstOrDefault(c => c.Appliance == next.Appliance && c.Time.ToDateTimeOffset() == start && (next.Dish.Length == 0 || c.Dish == next.Dish)) is { } clash)
            return $"Wants the {name} at {clash.Celsius} °C, while {clash.WithDish} has it at {clash.WithCelsius} °C";
        return next.Celsius > 0 ? $"Uses the {name} at {next.Celsius} °C" : $"Uses the {name} as it is";
    }

    private static string TurnOn(string what, DateTimeOffset at, int minutes, DateTimeOffset now, TimeZoneInfo zone) =>
        $"{what} {(at > now ? $"at {CookPlanText.Clock(at, zone)}" : "now, if it isn't on yet")}{(minutes > 0 ? $": {minutes} min to heat" : "")}";
}
