using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

/// <summary>
/// Makes changes to a recipe one line at a time, or puts them back: the same thing the other way round. A line that isn't as the change says it was is left alone, wherever in the
/// recipe it has moved to. Pure.
/// </summary>
public static class RecipeChanging
{
    /// <summary>The recipe with those that can be made, and the numbers of those that can't. <paramref name="recipe"/> isn't touched.</summary>
    public static (Recipe Recipe, IReadOnlyList<int> Left) Make(Recipe recipe, IReadOnlyCollection<RecipeChangeEntity> changes, bool back = false)
    {
        // What stays keeps its place until the last: lines are taken out, then put in.
        var inOrder = changes.Select(c => back ? Reversed(c) : c).OrderBy(c => c.Kind != (short)RecipeChangeKind.Ingredient ? 1 : c.Before.Length == 0 ? 3 : c.After.Length == 0 ? 2 : 0).ThenBy(c => c.Number).ToList();
        var all = recipe.Clone();
        // Together first: a step may name an ingredient that only has that name once another has been made.
        if (inOrder.TrueForAll(c => TryOne(all, c)) && Sound(all, recipe)) return (all, []);

        var (made, left) = (recipe.Clone(), new List<int>());
        foreach (var change in inOrder)
        {
            var next = made.Clone();
            if (TryOne(next, change) && Sound(next, recipe)) made = next;
            else left.Add(change.Number);
        }

        return (made, left);
    }

    public static bool Can(Recipe recipe, RecipeChangeEntity change, bool back = false) => Make(recipe, [change], back).Left.Count == 0;

    /// <summary>No worse than it was: one from long ago may have something the rules wouldn't take now.</summary>
    private static bool Sound(Recipe changed, Recipe was) => RecipeValidator.Validate(changed) is { Count: 0 } || RecipeValidator.Validate(changed).Keys.All(RecipeValidator.Validate(was).ContainsKey);

    private static RecipeChangeEntity Reversed(RecipeChangeEntity c) => new()
    {
        Number = c.Number, Kind = c.Kind, Line = c.Line, PickGroup = c.PickGroup, Before = c.After, After = c.Before, BeforeMinutes = c.AfterMinutes, AfterMinutes = c.BeforeMinutes,
    };

    private static bool TryOne(Recipe r, RecipeChangeEntity c) => (RecipeChangeKind)c.Kind switch
    {
        RecipeChangeKind.Ingredient => Ingredient(r, c),
        RecipeChangeKind.Step => Step(r, c),
        RecipeChangeKind.Picks => Picks(r, c),
        _ => false,
    };

    private static bool Ingredient(Recipe r, RecipeChangeEntity c)
    {
        if (c.Before.Length == 0)
        {
            if (c.After.Length == 0) return false;
            r.Ingredients.Insert(c.Line > 0 ? Math.Min(c.Line - 1, r.Ingredients.Count) : r.Ingredients.Count, IngredientParser.Parse(c.After));
            return true;
        }

        if (At(r.Ingredients, c.Line, i => IngredientParser.LineOf(i) == c.Before) is not { } at) return false;
        if (c.After.Length == 0)
        {
            r.Ingredients.RemoveAt(at);
            return true;
        }

        var (was, now) = (r.Ingredients[at], IngredientParser.Parse(c.After));
        (now.PickGroup, now.PickedByDefault, now.PickOne) = (was.PickGroup, was.PickedByDefault, was.PickOne);
        r.Ingredients[at] = now;
        return true;
    }

    private static bool Step(Recipe r, RecipeChangeEntity c)
    {
        var timed = c.BeforeMinutes > 0 && c.AfterMinutes > 0;
        if (At(r.Method, c.Line, s => s.Text == c.Before && (!timed || s.Timing is { Kind: StepTimingKind.Fixed } t && t.Minutes == c.BeforeMinutes)) is not { } at) return false;
        r.Method[at].Text = c.After;
        if (timed) r.Method[at].Timing.Minutes = c.AfterMinutes;
        return true;
    }

    private static bool Picks(Recipe r, RecipeChangeEntity c)
    {
        var group = r.Ingredients.Where(i => string.Equals(i.PickGroup, c.PickGroup, StringComparison.OrdinalIgnoreCase)).ToList();
        var wanted = Names(c.After);
        if (c.PickGroup.Length == 0 || !Usual(group).SetEquals(Names(c.Before)) || !wanted.IsSubsetOf(group.Select(i => i.Name))) return false;
        foreach (var line in group) line.PickedByDefault = wanted.Contains(line.Name);
        return true;
    }

    /// <summary>What's used of a group when nobody says.</summary>
    internal static HashSet<string> Usual(IReadOnlyCollection<Ingredient> group, IngredientPicks? picks = null) =>
        group.Where(i => IngredientPicking.Uses(i, group, picks)).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static HashSet<string> Names(string lines) => lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where it was, else the only one like it.</summary>
    private static int? At<T>(IReadOnlyList<T> items, int line, Func<T, bool> same)
    {
        if (line >= 1 && line <= items.Count && same(items[line - 1])) return line - 1;
        var found = Enumerable.Range(0, items.Count).Where(i => same(items[i])).Take(2).ToList();
        return found is [var one] ? one : null;
    }
}
