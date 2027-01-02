using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>How the recipes in a meal's favourites are made: what's picked from each and how well done a roast is (ADR-0017 D16).</summary>
public static class FavouriteMade
{
    /// <summary>What's wrong with what's said of one recipe, for a favourite or a planned meal; null for nothing.</summary>
    public static async Task<string?> ProblemAsync(MiseDbContext db, Guid recipe, IngredientPicks? picks, Doneness doneness, CancellationToken ct)
    {
        if (IngredientPicking.Problem(picks) is { } problem) return problem;
        if (doneness == Doneness.Unspecified) return null;
        if (await CookPlanSource.LoadAsync(db, recipe, ct) is not (_, { } guide)) return "Only a recipe with a roast guide can be said to be rare or well done.";
        return Enum.IsDefined(doneness) ? CookPlanner.DonenessError(guide, doneness) : "Unknown doneness.";
    }

    /// <summary>What's said, checked and ready to store. What's as the recipe has it anyway needs no row.</summary>
    public static async Task<List<PizzaMadeEntity>> CheckAsync(MiseDbContext db, SavedPizza input, CancellationToken ct)
    {
        List<PizzaMadeEntity> rows = [];
        if (input.Made.Count == 0) return rows;
        if (input.Made.Select(m => m.RecipeId).Distinct(StringComparer.OrdinalIgnoreCase).Count() < input.Made.Count) throw RpcErrors.Invalid("made", "Say how each recipe is made once.");
        var making = Making(input.Toppings);
        var recipes = await RecipesAsync(db, making, ct);
        foreach (var made in input.Made)
        {
            if (!Guid.TryParse(made.RecipeId, out var id) || !making.Contains(id) || !recipes.TryGetValue(id, out var recipe)) throw RpcErrors.Invalid("made", "One of those recipes isn't made in it.");
            if (await ProblemAsync(db, id, made.Picks, made.Doneness, ct) is { } problem) throw RpcErrors.Invalid("made", problem);
            var picks = made.Picks is null || IngredientPicking.Same(recipe.Lines, made.Picks, null) ? null : IngredientPicking.Resolve(recipe.Lines, made.Picks);
            if (picks is null && made.Doneness == Doneness.Unspecified) continue;
            rows.Add(new PizzaMadeEntity
            {
                RecipeId = id, Picks = IngredientPicking.Store(picks), Doneness = made.Doneness == Doneness.Unspecified ? null : (short)made.Doneness,
                PickGroups = picks is null ? null : [.. IngredientPicking.Groups(recipe.Lines).Select(g => g.Group)],
            });
        }

        return rows;
    }

    /// <summary>What the kept ones say, by their ids, as the recipes are now: what has gone from one since is as usual.</summary>
    public static async Task<ILookup<Guid, FavouriteRecipe>> ReadAsync(MiseDbContext db, IReadOnlyCollection<PizzaEntity> kept, CancellationToken ct)
    {
        List<Guid> ids = [.. kept.Where(p => p.SavedMealId is not null).Select(p => p.Id)];
        var rows = ids.Count == 0 ? [] : await db.PizzaMade.AsNoTracking().Where(m => ids.Contains(m.PizzaId)).ToListAsync(ct);
        var recipes = await RecipesAsync(db, [.. rows.Select(r => r.RecipeId)], ct);
        // In the order its lines are in. The version before can change what's in one and leave what was said of a recipe that's no longer there.
        return kept.SelectMany(p => Making(PizzaRules.ToToppings(p)).Select(r => rows.Find(m => m.PizzaId == p.Id && m.RecipeId == r)).OfType<PizzaMadeEntity>())
            .Select(row => (row.PizzaId, Made: Now(row, recipes[row.RecipeId]))).Where(m => m.Made.Picks is not null || m.Made.Doneness != Doneness.Unspecified).ToLookup(m => m.PizzaId, m => m.Made);
    }

    /// <summary>What every favourite has picked from one recipe, as it is now.</summary>
    public static async Task<List<IngredientPicks>> PicksAsync(MiseDbContext db, Guid recipe, IReadOnlyCollection<Ingredient> lines, CancellationToken ct) =>
        [.. (await db.PizzaMade.AsNoTracking().Where(m => m.RecipeId == recipe && m.Picks != null).ToListAsync(ct)).Select(m => IngredientPicking.Kept(lines, m.Picks!, m.PickGroups ?? [])).OfType<IngredientPicks>()];

    private static FavouriteRecipe Now(PizzaMadeEntity row, Source recipe)
    {
        var made = new FavouriteRecipe { RecipeId = row.RecipeId.ToString(), Doneness = row.Doneness is { } done && recipe.Done.Contains(done) ? (Doneness)done : Doneness.Unspecified };
        if (row.Picks is null) return made;
        var picks = IngredientPicking.Kept(recipe.Lines, row.Picks, row.PickGroups ?? []);
        if (!IngredientPicking.Same(recipe.Lines, picks, null)) made.Picks = picks;
        return made;
    }

    private static List<Guid> Making(IEnumerable<Ingredient> lines) =>
        [.. lines.Where(MealLines.IsMade).Select(l => Guid.TryParse(l.Meal.RecipeId, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct()];

    /// <summary>What there is to say of a recipe: its lines to pick from, and the ways its roast guide has.</summary>
    private sealed record Source(IReadOnlyList<Ingredient> Lines, IReadOnlyList<short> Done);

    private static async Task<Dictionary<Guid, Source>> RecipesAsync(MiseDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rows = await db.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new
        {
            r.Id,
            Lines = r.Ingredients.Where(i => i.PickGroup != "").OrderBy(i => i.Position).Select(i => new { i.Name, i.PickGroup, i.PickedByDefault, i.PickOne }).ToList(),
            Done = db.RoastProfiles.Where(p => p.Id == r.RoastProfileId).SelectMany(p => p.Timings).Select(t => t.Doneness).ToList(),
        }).AsSplitQuery().ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => new Source([.. r.Lines.Select(l => new Ingredient { Name = l.Name, PickGroup = l.PickGroup, PickedByDefault = l.PickedByDefault, PickOne = l.PickOne })], r.Done));
    }
}
