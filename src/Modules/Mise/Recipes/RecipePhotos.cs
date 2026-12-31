using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

/// <summary>The rules for a recipe's photos (ADR-0015): their order, which is the main one, and which step each is of.</summary>
public static class RecipePhotos
{
    /// <summary>The longest side of the picture for lists: sharp on a phone in the largest place one is shown.</summary>
    public const int SmallSide = 480;

    public const int MostCaption = 200;

    /// <summary>The one a recipe is known by: the first of the dish. Null when it has none, whatever its steps have.</summary>
    public static RecipePhoto? Main(this Recipe recipe) => recipe.Photos.FirstOrDefault(p => p.StepNumber == 0);

    internal static RecipePhoto? Main(this RecipeEntity recipe) => InOrder(recipe.Photos).FirstOrDefault(p => p.StepPosition is null)?.ToContract();

    internal static IEnumerable<RecipePhotoEntity> InOrder(IEnumerable<RecipePhotoEntity> photos) => photos.OrderBy(p => p.Position).ThenBy(p => p.Id);

    internal static RecipePhoto ToContract(this RecipePhotoEntity p) => new()
    {
        Id = p.Id.ToString(), StepNumber = p.StepPosition is { } at ? at + 1 : 0, Caption = p.Caption, Width = p.Width, Height = p.Height, SmallWidth = p.SmallWidth, SmallHeight = p.SmallHeight,
        SizeBytes = p.SizeBytes, CreateTime = Timestamp.FromDateTimeOffset(p.AddedAt),
    };

    /// <summary>
    /// Puts each photo of a step where its step now is, once <paramref name="recipe"/> has its new steps: with the step <paramref name="given"/> names it on, else with one of the same words. One whose step has gone is a photo of
    /// the dish, after the others, so it doesn't become the main one while there's another.
    /// </summary>
    internal static void Follow(RecipeEntity recipe, IReadOnlyList<RecipeStepEntity> before, Recipe given)
    {
        var steps = recipe.Steps.OrderBy(s => s.Position).ToList();
        var named = new Dictionary<Guid, int>();
        // Blank steps are dropped, as they are from the recipe.
        foreach (var (step, at) in given.Method.Where(s => !string.IsNullOrWhiteSpace(s.Text)).Select((s, at) => (s, at)))
            foreach (var id in step.PhotoIds) if (Guid.TryParse(id, out var photo)) named.TryAdd(photo, at);

        var last = recipe.Photos.Count == 0 ? 0 : recipe.Photos.Max(p => p.Position);
        foreach (var photo in InOrder(recipe.Photos).ToList())
        {
            var was = photo.StepPosition;
            photo.StepPosition = named.TryGetValue(photo.Id, out var on) ? on : was is { } from ? SameWords(from, before, steps) : null;
            if (was is not null && photo.StepPosition is null) photo.Position = ++last;
        }
    }

    /// <summary>Where the step that was at <paramref name="from"/> is, by its words; the same one along when several say the same.</summary>
    private static int? SameWords(int from, IReadOnlyList<RecipeStepEntity> before, List<RecipeStepEntity> now)
    {
        if (before.FirstOrDefault(s => s.Position == from) is not { } step) return null;
        var along = before.Count(s => s.Position < from && s.Text == step.Text);
        var same = now.Where(s => s.Text == step.Text).ToList();
        return same.Count == 0 ? null : same[Math.Min(along, same.Count - 1)].Position;
    }

    /// <summary>Holds a recipe for the rest of the transaction, so what's counted and ordered stays true. False when there's none.</summary>
    internal static async Task<bool> HoldRecipeAsync(this MiseDbContext db, Guid id, CancellationToken ct) =>
        (await db.Recipes.Where(r => r.Id == id).ForUpdate().Select(r => r.Id).ToListAsync(ct)).Count == 1;
}
