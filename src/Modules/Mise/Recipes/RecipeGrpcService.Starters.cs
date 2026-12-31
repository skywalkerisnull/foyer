using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Plans;
using Mise.Server.Products;

namespace Mise.Server.Recipes;

/// <summary>The recipes that come with Mise, and adding them to the household's own.</summary>
public sealed partial class RecipeGrpcService
{
    public override async Task<ListStarterRecipesResponse> ListStarterRecipes(ListStarterRecipesRequest request, ServerCallContext context)
    {
        var titles = await TitlesAsync(context.CancellationToken);
        var response = new ListStarterRecipesResponse();
        foreach (var starter in StarterRecipes.Default.Recipes)
        {
            // As it would be once added, with what's worked out from it (its equipment, whole batches).
            var recipe = New(starter.Recipe).ToContract();
            (recipe.Id, recipe.CreateTime, recipe.UpdateTime) = ("", null, null);
            response.Starters.Add(new StarterRecipe { StarterId = starter.StarterId, Shows = starter.Shows, Recipe = recipe, Added = titles.ContainsKey(Title(recipe.Title)) });
        }

        response.Meals.AddRange(StarterRecipes.Default.Meals);
        return response;
    }

    [Authorize(Policy = MisePolicies.Recipes)]
    public override async Task<AddStarterRecipesResponse> AddStarterRecipes(AddStarterRecipesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var wanted = request.StarterIds.ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0) throw Invalid(new() { ["starter_ids"] = "Choose at least one recipe." });
        if (wanted.Except(StarterRecipes.Default.Recipes.Select(s => s.StarterId)).Any()) throw Invalid(new() { ["starter_ids"] = "One of those isn't a starter recipe." });

        var user = context.GetHttpContext().User;
        var titles = await TitlesAsync(ct);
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
        var response = new AddStarterRecipesResponse { Recipes = { added.Select(e => e.ToContract(includeDetail: false)) } };
        if (added.Count > 0 && (await authorization.AuthorizeAsync(user, MisePolicies.Plan)).Succeeded) await AddMealsAsync(added, titles, response, ct);
        if (added.Count > 0 && !request.WithoutProducts && (await authorization.AuthorizeAsync(user, MisePolicies.Shopping)).Succeeded)
            response.ProductsAdded = await AddProductsAsync(added, ct);
        await db.SaveChangesAsync(ct);
        return response;
    }

    private static string Title(string title) => title.Trim().ToLowerInvariant();

    private async Task<Dictionary<string, Guid>> TitlesAsync(CancellationToken ct) =>
        (await db.Recipes.AsNoTracking().Select(r => new { r.Title, r.Id }).ToListAsync(ct)).GroupBy(r => Title(r.Title)).ToDictionary(g => g.Key, g => g.First().Id);

    private RecipeEntity New(Recipe recipe)
    {
        var now = clock.GetUtcNow();
        var entity = new RecipeEntity { Id = Guid.CreateVersion7(), Title = "", CreatedAt = now, UpdatedAt = now };
        entity.Apply(recipe);
        return entity;
    }

    /// <summary>A meal is made once every recipe in it is there and one of them has just come, unless there's one of its name.</summary>
    private async Task AddMealsAsync(List<RecipeEntity> added, Dictionary<string, Guid> titles, AddStarterRecipesResponse response, CancellationToken ct)
    {
        var starters = StarterRecipes.Default.Recipes.ToDictionary(s => s.StarterId, s => s.Recipe);
        foreach (var meal in StarterRecipes.Default.Meals)
        {
            var dishes = meal.StarterIds.Select(id => starters[id]).ToList();
            if (!dishes.All(d => titles.ContainsKey(Title(d.Title))) || !dishes.Any(d => added.Any(a => a.Title == d.Title))) continue;
            var key = TakeawayRules.NameKey(meal.Name);
            if (await db.SavedMeals.AnyAsync(m => m.NameKey == key, ct)) continue;
            var now = clock.GetUtcNow();
            var entity = new SavedMealEntity { Id = Guid.CreateVersion7(), Name = meal.Name, NameKey = key, CreatedAt = now, UpdatedAt = now };
            entity.Dishes.AddRange(dishes.Select((d, i) => new SavedMealDishEntity
            {
                Id = Guid.CreateVersion7(), SavedMealId = entity.Id, Position = (short)i, RecipeId = titles[Title(d.Title)], Title = d.Title, Course = (short)d.Course,
            }));
            db.SavedMeals.Add(entity);
            response.MealsAdded.Add(meal.Name);
        }
    }

    /// <summary>The household's own choice of product always stays: only what has none gets one.</summary>
    private async Task<int> AddProductsAsync(List<RecipeEntity> added, CancellationToken ct)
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
