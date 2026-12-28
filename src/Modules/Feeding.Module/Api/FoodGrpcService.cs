using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models.Solids;
using Feeding.Services;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Solids)]
internal sealed class FoodGrpcService(Records records, FoodBook book, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes) : FoodService.FoodServiceBase
{
    private const string What = "Food";

    [EveryChilds]
    public override async Task<ListFoodsResponse> ListFoods(ListFoodsRequest request, ServerCallContext context)
    {
        var page = await OpenAsync(request.TimeZone, context.CancellationToken);
        return new() { Foods = { page.All.Where(f => request.ShowDeleted || !f.IsDeleted).Select(page.ToContract) } };
    }

    [EveryChilds]
    public override async Task<GetFoodResponse> GetFood(GetFoodRequest request, ServerCallContext context) => new() { Food = await ReadAsync(request.Id, request.TimeZone, context.CancellationToken) };

    [EveryChilds]
    public override async Task<ListFoodKindsResponse> ListFoodKinds(ListFoodKindsRequest request, ServerCallContext context)
    {
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var answer = new ListFoodKindsResponse();
        foreach (var kind in (await db.FoodClassifications.AsNoTracking().OrderBy(c => c.Name).ToListAsync(context.CancellationToken)).Where(c => !FoodBook.IsAllergen(c)))
        {
            var sent = new FoodKind { Id = kind.Id, Name = kind.Name };
            if (kind.DefaultFrequencyDays is { } days) sent.EveryDays = days;
            answer.Kinds.Add(sent);
        }

        return answer;
    }

    public override async Task<ListAllergensResponse> ListAllergens(ListAllergensRequest request, ServerCallContext context)
    {
        var page = await OpenAsync(request.TimeZone, context.CancellationToken);
        return new() { Allergens = { page.Groups.Select(page.ToContract) } };
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    [EveryChilds]
    public override async Task<CreateFoodResponse> CreateFood(CreateFoodRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Food ?? new(), context.CancellationToken);
        var problems = new Problems();
        var id = problems.ClientId(sent.ClientId);
        problems.ThrowIfAny();
        var made = await records.MakeOnceAsync<SolidFood>(id, What, Any, async () =>
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = new SolidFood { ClientId = id, CreatedAt = records.Now, SortOrder = (await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).MaxAsync(f => (int?)f.SortOrder, ct) ?? 0) + 10 };
            await ApplyAsync(db, row, sent, records.Now, ct);
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await changes.NotifyDataChanged();
            return row;
        }, ct);
        return new() { Food = await ReadAsync(made.Id, "", ct) };
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    [EveryChilds]
    public override async Task<UpdateFoodResponse> UpdateFood(UpdateFoodRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Food ?? new(), context.CancellationToken);
        await records.UpdateAsync<SolidFood>(sent.Id, sent.UpdateTime, What, Any, async (db, row) =>
        {
            await db.Entry(row).Collection(f => f.Classifications).LoadAsync(ct);
            await db.Entry(row).Collection(f => f.HierarchyAsChild).LoadAsync(ct);
            await ApplyAsync(db, row, sent, records.Now, ct);
        }, ct);
        return new() { Food = await ReadAsync(sent.Id, "", ct) };
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    [EveryChilds]
    public override async Task<DeleteFoodResponse> DeleteFood(DeleteFoodRequest request, ServerCallContext context)
    {
        await records.ChangeAsync<SolidFood>(request.Id, What, Any, row =>
        {
            (row.IsDeleted, row.DeletedAt) = (true, records.Now);
            return true;
        }, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Food)]
    [EveryChilds]
    public override async Task<RestoreFoodResponse> RestoreFood(RestoreFoodRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await records.ChangeAsync<SolidFood>(request.Id, What, Any, async (db, row) =>
        {
            if (!row.IsDeleted) return false;
            var problems = new Problems();
            await UnusedAsync(db, row.Id, row.Name, problems, ct);
            problems.ThrowIfAny();
            (row.IsDeleted, row.DeletedAt) = (false, null);
            return true;
        }, ct, evenDeleted: true);
        return new() { Food = await ReadAsync(request.Id, "", ct) };
    }

    private static bool Any(SolidFood _) => true;

    private Task<FoodBook.Page> OpenAsync(string timeZone, CancellationToken ct) => book.OpenAsync(FoodBook.Today(records.Now, timeZone), ct);

    private async Task<Food> ReadAsync(int id, string timeZone, CancellationToken ct)
    {
        var page = await OpenAsync(timeZone, ct);
        // One that was made and has since been deleted is still what was made.
        return page.Find(id) is { } food ? page.ToContract(food) : throw Problems.NotFound(What);
    }

    private static async Task UnusedAsync(FeedingContext db, int id, string name, Problems problems, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        problems.Unless(!await db.SolidFoods.AnyAsync(f => f.Id != id && f.Name.ToLower() == lower, ct), "name", $"There's already a food called {name}.");
    }

    private static async Task ApplyAsync(FeedingContext db, SolidFood row, Food sent, DateTime now, CancellationToken ct)
    {
        var (problems, name) = (new Problems(), sent.Name.Trim());
        problems.Unless(name.Length > 0, "name", "Enter a name.");
        problems.Unless(name.Length <= 200, "name", "Use 200 characters or fewer.");
        // Today's app lets two have one name: each can still be changed.
        if (name.Length > 0 && name != row.Name) await UnusedAsync(db, row.Id, name, problems, ct);
        problems.Unless(sent.Tier is Contracts.V1.FoodTier.Food or Contracts.V1.FoodTier.Ingredient, "tier", "Say whether it's one thing or made from others.");
        problems.Unless(!sent.HasEveryDays || sent.EveryDays is >= 0 and <= 365, "every_days", "Use 0 to 365 days.");

        var kinds = await db.FoodClassifications.ToListAsync(ct);
        var wanted = sent.KindIds.ToHashSet();
        problems.Unless(wanted.All(id => kinds.Any(k => k.Id == id)), "kind_ids", "Choose from the kinds there are.");

        var foods = await db.SolidFoods.AsNoTracking().Include(f => f.HierarchyAsParent).ToListAsync(ct);
        var from = sent.MadeFrom.ToHashSet();
        var had = row.HierarchyAsChild.Select(l => l.ParentId).ToHashSet();
        problems.Unless(!from.Contains(row.Id) || row.Id == 0, "made_from", "It can't be made from itself.");
        problems.Unless(from.All(id => foods.Any(f => f.Id == id)), "made_from", "Choose from the foods there are.");
        if (row.Id != 0 && foods.FirstOrDefault(f => from.Contains(f.Id) && FoodRules.AndMadeFrom(foods, [row.Id]).Contains(f.Id) && !had.Contains(f.Id)) is { } loop)
            problems.Add("made_from", $"{loop.Name} is made from this.");
        problems.ThrowIfAny();
        if (name != row.Name)
        {
            // "Scrambled eggs", made from nothing: no other check would ever know it for egg, so it's asked while there's someone to say.
            await FoodBook.AskForEachAsync(db, DateOnly.FromDateTime(now), "name", sent.EvenIfReacted, sent.AlsoIfReacted, book =>
            {
                var named = FoodRules.OnlyNamedIn(name, from, [.. book.All.Where(f => f.Id != row.Id)], book.Reacted).Select(f => f.Id).ToList();
                return (named, $"The name has {book.Named(named)} in it. ", $" If this is made from {book.Named(named)}, say so here too.");
            }, ct);
        }

        (row.Name, row.Tier, row.DefaultFrequencyDays) = (name, sent.Tier == Contracts.V1.FoodTier.Ingredient ? Models.Solids.FoodTier.Ingredient : Models.Solids.FoodTier.Food, sent.HasEveryDays ? sent.EveryDays : null);
        var allergen = kinds.FirstOrDefault(FoodBook.IsAllergen);
        if (sent.Allergen && allergen is null)
        {
            allergen = await FoodBook.AllergenAsync(db, row.CreatedAt, ct);
            kinds.Add(allergen);
        }

        foreach (var kind in kinds)
        {
            var (has, wants) = (row.Classifications.Contains(kind), kind == allergen ? sent.Allergen : wanted.Contains(kind.Id));
            if (wants && !has) row.Classifications.Add(kind);
            if (has && !wants) row.Classifications.Remove(kind);
        }

        // A link to one that's been deleted isn't shown, so its absence isn't a wish to be rid of it.
        foreach (var link in row.HierarchyAsChild.Where(l => !from.Contains(l.ParentId) && foods.Any(f => f.Id == l.ParentId)).ToList()) row.HierarchyAsChild.Remove(link);
        foreach (var id in from.Except(had)) row.HierarchyAsChild.Add(new() { ParentId = id });
    }
}
