using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>The meals that come with Mise, and adding them to the household's own.</summary>
public sealed partial class SavedMealGrpcService
{
    public override async Task<ListStarterMealsResponse> ListStarterMeals(ListStarterMealsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var names = (await db.SavedMeals.AsNoTracking().Select(m => m.NameKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var titles = await new StarterAdder(db, clock).TitlesAsync(ct);
        var all = StarterRecipes.Default.Recipes.ToDictionary(s => s.StarterId, s => new StarterRecipeHere(null, s.Recipe.Title, s.Recipe.Bases), StringComparer.Ordinal);
        var words = PartKinds.Words(settings.Get(MiseSettings.PartWords));
        return new ListStarterMealsResponse
        {
            Starters =
            {
                StarterMeals.Default.Ids.Select(id =>
                {
                    var meal = SavedMealReader.Finish(StarterMeals.Default.Meal(id, all), words);
                    return new StarterSavedMeal
                    {
                        StarterId = id, Shows = StarterMeals.Default.Shows(id), Meal = meal, Added = names.Contains(TakeawayRules.NameKey(meal.Name)),
                        RecipeTitles = { StarterMeals.Default.RecipesOf(id).Select(r => all[r].Title).Where(t => !titles.ContainsKey(StarterAdder.Title(t))) },
                    };
                }),
            },
        };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<AddStarterMealsResponse> AddStarterMeals(AddStarterMealsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        List<string> wanted = [.. StarterMeals.Default.Ids.Where(request.StarterIds.Contains)];
        if (wanted.Count == 0) throw RpcErrors.Invalid("starter_ids", "Choose at least one meal.");
        if (request.StarterIds.Any(id => !wanted.Contains(id))) throw RpcErrors.Invalid("starter_ids", "One of those isn't a meal that comes with Mise.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One at a time, so two people pressing at once don't both add the same one.
        await db.TakeTurnAsync("mise.starter-meals", ct);
        var names = (await db.SavedMeals.Select(m => m.NameKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        wanted.RemoveAll(id => names.Contains(TakeawayRules.NameKey(StarterMeals.Default.Meal(id, new Dictionary<string, StarterRecipeHere>()).Name)));
        var response = new AddStarterMealsResponse();
        var adder = new StarterAdder(db, clock);
        var titles = await adder.TitlesAsync(ct);
        var user = context.GetHttpContext().User;
        if ((await authorization.AuthorizeAsync(user, MisePolicies.Recipes)).Succeeded)
        {
            var added = await adder.AddRecipesAsync(wanted.SelectMany(StarterMeals.Default.RecipesOf).ToHashSet(StringComparer.Ordinal), titles, ct);
            if (added.Count > 0 && (await authorization.AuthorizeAsync(user, MisePolicies.Shopping)).Succeeded) await adder.AddProductsAsync(added, ct);
            response.RecipeTitles.AddRange(added.Select(r => r.Title));
            await db.SaveChangesAsync(ct);
        }

        var ids = titles.Values.ToList();
        var bases = await db.Recipes.AsNoTracking().Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => new { r.Title, r.Bases }, ct);
        var have = StarterRecipes.Default.Recipes.Where(s => titles.ContainsKey(StarterAdder.Title(s.Recipe.Title)))
            .ToDictionary(s => s.StarterId, s => titles[StarterAdder.Title(s.Recipe.Title)] is var id ? new StarterRecipeHere(id, bases[id].Title, bases[id].Bases) : null!, StringComparer.Ordinal);
        foreach (var id in wanted)
        {
            var meal = StarterMeals.Default.Meal(id, have);
            var entity = new SavedMealEntity { Id = Guid.CreateVersion7(), Name = "", NameKey = "", CreatedAt = clock.GetUtcNow() };
            db.SavedMeals.Add(entity);
            await ApplyAsync(entity, meal, ct);
            await AddKindsAsync(entity, meal.Kinds, ct);
            response.SavedMeals.Add((await SavedMealReader.ReadAsync(db, settings, ct, entity.Id)).Single());
        }

        await tx.CommitAsync(ct);
        return response;
    }

    /// <summary>A meal's ready-made kinds, but for those the household has already. A pizza's are everybody's saved pizzas.</summary>
    private async Task AddKindsAsync(SavedMealEntity meal, IReadOnlyList<SavedPizza> kinds, CancellationToken ct)
    {
        Guid? of = meal.Sized ? null : meal.Id;
        var names = (await db.Pizzas.Where(p => p.EntryId == null && p.SessionId == null && p.SavedMealId == of).Select(p => p.NameKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var kind in kinds.Where(k => names.Add(PizzaRules.Key(k.Name))))
        {
            var row = PizzaRules.ToEntity(kind.Name, 1, kind.Toppings, kind.WrittenMm, meal.WrittenMm, 0, clock.GetUtcNow());
            row.SavedMealId = of;
            db.Pizzas.Add(row);
        }

        await db.SaveChangesAsync(ct);
    }
}
