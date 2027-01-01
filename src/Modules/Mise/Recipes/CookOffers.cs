using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

/// <summary>
/// What a cook says for certain about its recipe, worked out as it's finished: a step that was given longer, what was picked twice running, and what a roast really weighed.
/// Never a timer that only ran on, as nobody may have been there to hear it, nor how many it was for, which the start sheet already sees to. Pure.
/// </summary>
public static class CookOffers
{
    /// <summary>A weight nearer than this is the same piece of meat.</summary>
    private const double Near = 0.1;

    /// <param name="plan">As it was cooked.</param>
    /// <param name="before">What was picked the last time it was cooked, when it has been.</param>
    /// <param name="cookedFor">Everyone it was made for, with what's frozen and for later.</param>
    /// <param name="main">Whether it's the cook's own recipe, and not one of the dishes with it: only that one's picks and weight are its own.</param>
    /// <param name="kept">What the household's favourites have picked from it.</param>
    public static IEnumerable<RecipeChangeEntity> Of(Recipe recipe, CookSessionEntity session, CookPlan plan, IReadOnlyCollection<CookSessionTimerEntity> timers, (string[]? Picks, bool There) before, int cookedFor, bool main, IReadOnlyCollection<IngredientPicks> kept)
    {
        foreach (var timer in timers.Where(t => t.AddedSeconds >= 60))
        {
            if (plan.Steps.FirstOrDefault(s => s.Number == timer.StepNumber) is not { } step || step.RecipeId != recipe.Id || step.RecipeStepNumber < 1 || step.RecipeStepNumber > recipe.Method.Count) continue;
            var its = recipe.Method[step.RecipeStepNumber - 1];
            if (its.Timing is not { Kind: StepTimingKind.Fixed, Minutes: > 0 and var minutes } || minutes != step.Minutes) continue;
            yield return new() { Kind = (short)RecipeChangeKind.Step, Line = (short)step.RecipeStepNumber, Before = its.Text, After = its.Text, BeforeMinutes = minutes, AfterMinutes = minutes + timer.AddedSeconds / 60 };
        }

        if (!main) yield break;
        if (session.Picks is not null && before is { There: true, Picks: not null })
        {
            var (now, last) = (IngredientPicking.Load(session.Picks), IngredientPicking.Load(before.Picks));
            foreach (var (group, lines) in IngredientPicking.Groups(recipe.Ingredients))
            {
                var (usual, used) = (RecipeChanging.Usual(lines), RecipeChanging.Usual(lines, now));
                if (used.Count == 0 || used.SetEquals(usual) || !used.SetEquals(RecipeChanging.Usual(lines, last))) continue;
                // A favourite is where that way of making it is kept: the recipe stays as it is for the rest.
                if (kept.Any(k => used.SetEquals(RecipeChanging.Usual(lines, k)))) continue;
                yield return new() { Kind = (short)RecipeChangeKind.Picks, PickGroup = group, Before = string.Join('\n', lines.Select(l => l.Name).Where(usual.Contains)), After = string.Join('\n', lines.Select(l => l.Name).Where(used.Contains)) };
            }
        }

        if (session.WeightGrams > 0 && session.PizzaMm is null && recipe.Servings > 0 && cookedFor > 0 && WeighedMeat.Find(recipe, IngredientPicking.Load(session.Picks)) is { } at)
        {
            var line = recipe.Ingredients[at];
            var says = line.Quantity * (line.Unit == "kg" ? 1000 : 1);
            // To the nearest 50 g: nobody buys it closer than that.
            var was = Math.Round(session.WeightGrams * (double)recipe.Servings / cookedFor / 50) * 50;
            if (was < 50 || Math.Abs(was - says) < says * Near) yield break;
            var changed = line.Clone();
            (changed.Quantity, changed.Unit) = was >= 1000 ? (was / 1000, "kg") : (was, "g");
            changed.ClearSecondQuantity();
            (changed.SecondUnit, changed.OriginalText) = ("", "");
            yield return new() { Kind = (short)RecipeChangeKind.Ingredient, Line = (short)(at + 1), Before = IngredientParser.LineOf(line), After = IngredientParser.LineOf(changed) };
        }
    }

    /// <summary>What it did and what's offered, and what to press.</summary>
    public static (string Says, string Yes) Words(RecipeChangeEntity c, int servings)
    {
        switch ((RecipeChangeKind)c.Kind)
        {
            case RecipeChangeKind.Step:
                var more = c.AfterMinutes - c.BeforeMinutes;
                return ($"Step {c.Line} was given {more} more {(more == 1 ? "minute" : "minutes")}. Make it {c.AfterMinutes}?", $"Make it {c.AfterMinutes} min");
            case RecipeChangeKind.Picks:
                return ($"It was made with {Web.CookText.Names([.. c.After.Split('\n')])} the last two times, not {Web.CookText.Names([.. c.Before.Split('\n')])}. Make that the usual?", "Make it the usual");
            default:
                var (is_, was) = (AmountText.First(IngredientParser.Parse(c.After)), AmountText.First(IngredientParser.Parse(c.Before)));
                return ($"The meat came to {is_} for {servings}, and the recipe says {was}. Change it?", $"Make it {is_}");
        }
    }
}
