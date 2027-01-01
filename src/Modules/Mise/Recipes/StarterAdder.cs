using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Plans;
using Mise.Server.Products;

namespace Mise.Server.Recipes;

/// <summary>Copies starter recipes into the household's own, with the products they're bought as: by themselves, or with a starter meal that needs them. Nothing is saved here.</summary>
public sealed class StarterAdder(MiseDbContext db, TimeProvider clock)
{
    public static string Title(string title) => title.Trim().ToLowerInvariant();

    /// <summary>The household's recipes by title: one it has is never added again.</summary>
    public async Task<Dictionary<string, Guid>> TitlesAsync(CancellationToken ct) =>
        (await db.Recipes.AsNoTracking().Select(r => new { r.Title, r.Id }).ToListAsync(ct)).GroupBy(r => Title(r.Title)).ToDictionary(g => g.Key, g => g.First().Id);

    public RecipeEntity New(Recipe recipe)
    {
        var now = clock.GetUtcNow();
        var entity = new RecipeEntity { Id = Guid.CreateVersion7(), Title = "", CreatedAt = now, UpdatedAt = now };
        entity.Apply(recipe);
        return entity;
    }

    /// <summary>Those of <paramref name="wanted"/> the household hasn't got, tracked; <paramref name="titles"/> has them afterwards.</summary>
    public async Task<List<RecipeEntity>> AddRecipesAsync(IReadOnlySet<string> wanted, Dictionary<string, Guid> titles, CancellationToken ct)
    {
        var guides = await db.RoastProfiles.Select(p => p.Id).ToListAsync(ct);
        var added = new List<RecipeEntity>();
        foreach (var starter in StarterRecipes.Default.Recipes.Where(s => wanted.Contains(s.StarterId) && !titles.ContainsKey(Title(s.Recipe.Title))))
        {
            var recipe = starter.Recipe.Clone();
            // Its roast guide may have been deleted here: then it's a recipe without a timer.
            if (recipe.RoastProfileId.Length > 0 && !guides.Contains(Guid.Parse(recipe.RoastProfileId)))
            {
                recipe.RoastProfileId = "";
                foreach (var step in recipe.Method.Where(s => s.Timing.Kind == StepTimingKind.RoastGuide)) step.Timing = new StepTiming { Kind = StepTimingKind.None };
            }

            var entity = New(recipe);
            added.Add(entity);
            titles[Title(entity.Title)] = entity.Id;
        }

        db.Recipes.AddRange(added);
        return added;
    }

    /// <summary>The household's own choice of product always stays: only what has none gets one.</summary>
    public async Task<int> AddProductsAsync(List<RecipeEntity> added, CancellationToken ct)
    {
        var known = (await db.ProductLinks.AsNoTracking().Where(l => l.RecipeId == null).Select(l => l.Ingredient).ToListAsync(ct)).Select(IngredientNames.Plain).ToHashSet(StringComparer.Ordinal);
        var products = StarterRecipes.Default.Products.ToDictionary(p => IngredientNames.Plain(p.Ingredient), StringComparer.Ordinal);
        var count = 0;
        foreach (var name in added.SelectMany(r => r.Ingredients).Select(i => IngredientNames.Plain(i.Name)).Distinct())
        {
            if (!products.TryGetValue(name, out var product) || !known.Add(name) || ProductAddress.Read(product.Url) is not { } address) continue;
            db.ProductLinks.Add(new ProductLinkEntity
            {
                Id = Guid.CreateVersion7(), Ingredient = product.Ingredient, IngredientKey = ShoppingListBuilder.Key(product.Ingredient), Store = (short)address.Store, Url = address.Url,
                Stockcode = address.Stockcode, Name = product.Name, PackQuantity = product.PackQuantity, PackUnit = product.PackUnit, Usual = true, UpdatedAt = clock.GetUtcNow(),
            });
            count++;
        }

        return count;
    }
}
