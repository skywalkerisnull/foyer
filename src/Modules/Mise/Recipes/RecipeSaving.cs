using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

/// <summary>Puts a checked recipe in place of the one that's there, inside a transaction that holds it (<c>HoldRecipeAsync</c>).</summary>
internal static class RecipeSaving
{
    /// <param name="entity">Tracked, with its lines, steps and photos.</param>
    public static async Task ReplaceAsync(MiseDbContext db, RecipeEntity entity, Recipe recipe, DateTimeOffset now, CancellationToken ct)
    {
        // Lines are replaced wholesale: drop the old ones before adding the new set. The old steps are kept
        // in hand so a steps-only update can carry their timers over.
        var previousSteps = entity.Steps.ToList();
        db.RemoveRange(entity.Ingredients);
        db.RemoveRange(entity.Steps);
        await db.SaveChangesAsync(ct);

        entity.Apply(recipe, previousSteps);
        RecipePhotos.Follow(entity, previousSteps, recipe);
        entity.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }
}
