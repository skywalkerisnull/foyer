using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;

namespace Mise.Server.Recipes;

/// <summary>Server-side rules for a recipe's content. Returns field → message, empty when valid.</summary>
public static class RecipeValidator
{
    public const int MaxPartName = 60;

    public static Dictionary<string, string> Validate(Recipe r)
    {
        var errors = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(r.Title)) errors["title"] = "A recipe needs a title.";
        else if (r.Title.Trim().Length > 200) errors["title"] = "Keep the title under 200 characters.";
        if (r.Description.Length > 4000) errors["description"] = "Keep the description under 4000 characters.";
        if (r.Servings is < 1 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        if (r.PrepMinutes is < 0 or > 10_000) errors["prep_minutes"] = "Prep time must be between 0 and 10000 minutes.";
        if (r.CookMinutes is < 0 or > 10_000) errors["cook_minutes"] = "Cook time must be between 0 and 10000 minutes.";
        if (r.SourceUrl.Length > 0 && (!Uri.TryCreate(r.SourceUrl.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || r.SourceUrl.Length > 2000))
            errors["source_url"] = "The source must be an http or https address.";
        if (r.Ingredients.Count > 200) errors["ingredients"] = "That's more than 200 ingredients.";
        else if (r.Ingredients.Any(i => string.IsNullOrWhiteSpace(i.Name) || i.Name.Length > 200 || i.Note.Length > 500 || i.OriginalText.Length > 500 || i.Unit.Length > 32))
            errors["ingredients"] = "Every ingredient needs a name; keep each line under 200 characters.";
        else if (r.Ingredients.Any(i => i.HasQuantity && (double.IsNaN(i.Quantity) || i.Quantity <= 0 || i.Quantity > 100_000)))
            errors["ingredients"] = "Ingredient quantities must be positive.";
        else if (r.Ingredients.Select(SecondError).FirstOrDefault(e => e is not null) is { } second)
            errors["ingredients"] = second;
        else if (r.Ingredients.Any(i => i.PickGroup.Trim().Length > IngredientPicking.MaxGroupLength))
            errors["ingredients"] = $"Keep each “Pick from” group's name to {IngredientPicking.MaxGroupLength} characters.";
        if (!Enum.IsDefined(r.Course)) errors["course"] = "Choose entrée, main, sauce, side or dessert.";
        if (r.MakesUnit.Trim().Length > 100 || r.MakesQuantity is not (0 or (>= 0.01 and <= 10_000)) || r.MakesQuantity > 0 != r.MakesUnit.Trim().Length > 0)
            errors["makes_quantity"] = "Say how many it makes, up to 10,000, and what of.";
        if (!Enum.IsDefined(r.Equipment)) errors["equipment"] = "Choose what it's made with from the list.";
        if (!Enum.IsDefined(r.Amounts)) errors["amounts"] = "Choose for who's eating, or whole batches.";
        if (r.Bases != 0 || r.BaseMm != 0)
        {
            if (r.Bases is < 1 or > 50) errors["bases"] = "Say how many pizza bases it makes, 1 to 50, or leave both blank.";
            else if (!Plans.PizzaSize.IsSize(r.BaseMm)) errors["bases"] = Plans.PizzaRules.SizeProblem;
        }

        if (!Enum.IsDefined(r.SidesOffer)) errors["sides_offer"] = "Choose yes, no or by what it's served as.";
        if (MethodError(r) is { } method) errors["method"] = method;
        if (r.Tags.Count > 30 || r.Tags.Any(t => t.Length > 50)) errors["tags"] = "Use at most 30 tags of up to 50 characters.";
        return errors;
    }

    /// <summary>What's wrong with a line's second amount: it's the first measured another way, so it needs that one, a number and a unit.</summary>
    private static string? SecondError(Ingredient i)
    {
        var unit = i.SecondUnit.Trim();
        if (!i.HasSecondQuantity) return unit.Length == 0 ? null : $"Say how many {unit} of {i.Name.Trim()}, or leave the second amount out.";
        if (!i.HasQuantity) return $"Give {i.Name.Trim()} a first amount before a second.";
        if (double.IsNaN(i.SecondQuantity) || i.SecondQuantity < 0.0001 || i.SecondQuantity > 100_000) return $"The second amount of {i.Name.Trim()} must be more than 0.";
        return unit.Length is 0 or > 32 ? $"Give the second amount of {i.Name.Trim()} a unit, like cups." : null;
    }

    /// <summary>
    /// The first problem with the method, from whichever field carries it: method when it has steps, steps otherwise.
    /// Steps are numbered from 1 after blank steps are dropped, as they are stored.
    /// </summary>
    private static string? MethodError(Recipe r)
    {
        var texts = r.Method.Count > 0 ? r.Method.Select(s => s.Text).ToList() : r.Steps.ToList();
        if (texts.Count > 200 || texts.Any(t => t.Length > 4000)) return "Keep the method under 200 steps of 4000 characters.";

        var n = 0;
        foreach (var text in texts.Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            n++;
            if (StepText.Problem(text, r.Ingredients, r.Bases > 0) is { } problem) return $"Step {n}: {problem}";
        }

        n = 0;
        var waits = 0L;
        foreach (var step in r.Method.Where(s => !string.IsNullOrWhiteSpace(s.Text)))
        {
            n++;
            if (!Enum.IsDefined(step.Appliance)) return $"Step {n}: choose none, oven or air fryer for what it cooks in.";
            if (step.Celsius != 0 && step.Appliance == Appliance.Unspecified) return $"Step {n}: choose what it cooks in for the temperature.";
            if (step.Celsius is not 0 and (< 30 or > 300)) return $"Step {n}: give a temperature of 30 to 300 °C, or leave it blank.";
            var t = step.Timing ?? new StepTiming();
            switch (t.Kind)
            {
                case StepTimingKind.Fixed when t.Minutes is < 1 or > 1440:
                    return $"Step {n}: give the timer 1 to 1440 minutes.";
                case StepTimingKind.PerKg when !(Math.Round(t.MinutesPerKg, 2) is > 0 and <= 600):
                    return $"Step {n}: give the minutes per kg, up to 600.";
                case StepTimingKind.PerKg when t.PlusMinutes is < 0 or > 1440:
                    return $"Step {n}: keep the extra minutes to 1440 or less.";
                case StepTimingKind.RoastGuide when r.RoastProfileId.Length == 0:
                    return $"Step {n} uses the roast guide: choose a roast guide for the recipe, or change the step's timer.";
                case StepTimingKind.RoastGuide when t.RoastStage is not (RoastStage.Unspecified or RoastStage.Bench or RoastStage.Oven or RoastStage.Rest):
                    return $"Step {n}: choose bench, oven or rest for the roast guide timer.";
                case StepTimingKind.LongWait when t.WaitMinutes is < LongWait.Least or > LongWait.Most:
                    return $"Step {n}: a long wait is 1 hour to 28 days.";
                case StepTimingKind.LongWait when t.ShortestMinutes != 0 && (t.ShortestMinutes < LongWait.Least || t.ShortestMinutes > t.WaitMinutes):
                    return $"Step {n}: the shortest wait can't be longer than what's best, or under an hour.";
                case StepTimingKind.LongWait when t.LongestMinutes != 0 && (t.LongestMinutes < t.WaitMinutes || t.LongestMinutes > LongWait.Most):
                    return $"Step {n}: the longest wait can't be shorter than what's best, or over 28 days.";
                case StepTimingKind.LongWait when !Enum.IsDefined(t.WaitPlace):
                    return $"Step {n}: choose the fridge, the bench or neither for where it waits.";
                case StepTimingKind.LongWait when t.PartName.Trim().Length > MaxPartName:
                    return $"Step {n}: keep what comes before the wait to {MaxPartName} characters.";
                case not (StepTimingKind.Unspecified or StepTimingKind.None or StepTimingKind.Fixed or StepTimingKind.PerKg or StepTimingKind.RoastGuide or StepTimingKind.LongWait):
                    return $"Step {n}: choose none, fixed, per kg, roast guide or long wait for the timer.";
            }

            waits += LongWait.Of(t)?.Longest ?? 0;
        }

        if (waits > LongWait.Most) return "Keep the long waits to 28 days altogether.";

        return null;
    }
}
