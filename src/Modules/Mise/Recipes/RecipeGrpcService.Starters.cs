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
        var titles = await new StarterAdder(db, clock).TitlesAsync(context.CancellationToken);
        var response = new ListStarterRecipesResponse();
        foreach (var starter in StarterRecipes.Default.Recipes)
        {
            // As it would be once added, with what's worked out from it (its equipment, whole batches).
            var recipe = new StarterAdder(db, clock).New(starter.Recipe).ToContract();
            (recipe.Id, recipe.CreateTime, recipe.UpdateTime) = ("", null, null);
            response.Starters.Add(new StarterRecipe { StarterId = starter.StarterId, Shows = starter.Shows, Recipe = recipe, Added = titles.ContainsKey(StarterAdder.Title(recipe.Title)) });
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
        var adder = new StarterAdder(db, clock);
        var titles = await adder.TitlesAsync(ct);
        var added = await adder.AddRecipesAsync(wanted, titles, ct);
        var response = new AddStarterRecipesResponse { Recipes = { added.Select(e => e.ToContract(includeDetail: false)) } };
        if (added.Count > 0 && (await authorization.AuthorizeAsync(user, MisePolicies.Plan)).Succeeded) await AddMealsAsync(added, titles, response, ct);
        if (added.Count > 0 && !request.WithoutProducts && (await authorization.AuthorizeAsync(user, MisePolicies.Shopping)).Succeeded)
            response.ProductsAdded = await adder.AddProductsAsync(added, ct);
        await db.SaveChangesAsync(ct);
        return response;
    }

    /// <summary>A meal is made once every recipe in it is there and one of them has just come, unless there's one of its name.</summary>
    private async Task AddMealsAsync(List<RecipeEntity> added, Dictionary<string, Guid> titles, AddStarterRecipesResponse response, CancellationToken ct)
    {
        var starters = StarterRecipes.Default.Recipes.ToDictionary(s => s.StarterId, s => s.Recipe);
        foreach (var meal in StarterRecipes.Default.Meals)
        {
            var dishes = meal.StarterIds.Select(id => starters[id]).ToList();
            if (!dishes.All(d => titles.ContainsKey(StarterAdder.Title(d.Title))) || !dishes.Any(d => added.Any(a => a.Title == d.Title))) continue;
            var key = TakeawayRules.NameKey(meal.Name);
            if (await db.SavedMeals.AnyAsync(m => m.NameKey == key, ct)) continue;
            var now = clock.GetUtcNow();
            var entity = new SavedMealEntity { Id = Guid.CreateVersion7(), Name = meal.Name, NameKey = key, CreatedAt = now, UpdatedAt = now };
            entity.Dishes.AddRange(dishes.Select((d, i) => new SavedMealDishEntity
            {
                Id = Guid.CreateVersion7(), SavedMealId = entity.Id, Position = (short)i, RecipeId = titles[StarterAdder.Title(d.Title)], Title = d.Title, Course = (short)d.Course,
            }));
            db.SavedMeals.Add(entity);
            response.MealsAdded.Add(meal.Name);
        }
    }
}
