using System.Security.Claims;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>Offers to cook a recipe once for two meals (<see cref="CookOnce"/>), and what's said to them (ADR-0013).</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class CookOnceGrpcService(MiseDbContext db, TimeProvider clock, IZones zones, MealServings servings, ISettings settings, WeekRule weekRule, Notifications.Listeners listeners, IPeople foyer)
    : CookOnceService.CookOnceServiceBase
{
    private const int MostDays = 62;
    private const short Planned = (short)MealEntryStatus.Planned;
    private const short RecipeKind = (short)MealKind.Recipe;
    private const short LeftoversKind = (short)MealKind.Leftovers;
    private const string Changed = "The plan has changed since: look again.";
    private const string TooLate = "It's being cooked, or was: it can't be put back now.";

    private DateOnly Today => Weeks.Today(clock, zones);

    public override async Task<ListCookOnceResponse> ListCookOnce(ListCookOnceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!Weeks.TryParse(request.StartDate, out var start)) throw RpcErrors.Invalid("start_date", "Give the first day as YYYY-MM-DD.");
        if (!Weeks.TryParse(request.EndDate, out var end) || end < start || end.DayNumber - start.DayNumber > MostDays) throw RpcErrors.Invalid("end_date", $"Give the last day as YYYY-MM-DD, at most {MostDays} days on.");

        var response = new ListCookOnceResponse();
        response.Accepted.AddRange(await AcceptedAsync(start, end, ct));
        if (!settings.Get(MiseSettings.OfferCookOnce)) return response;

        // Which are paired hangs on every meal of a recipe, so all of those that are on the plan here are looked at.
        var latest = settings.Get(MiseSettings.LeftoversLatest);
        var (from, until) = (start.AddDays(-latest), end.AddDays(latest));
        var recipes = await db.MealEntries.Where(m => m.Date >= from && m.Date <= until && m.Status == Planned && m.Kind == RecipeKind && m.PizzaMm == null && m.RecipeId != null && !m.Cooked)
            .GroupBy(m => m.RecipeId!.Value).Where(g => g.Count() > 1).Select(g => g.Key).ToListAsync(ct);
        if (recipes.Count == 0) return response;
        var (offers, contract) = await OffersAsync(recipes, ct);
        bool Asked(OnceMeal m) => m.Date >= start && m.Date <= end;
        response.Offers.AddRange(offers.Where(o => Asked(o.First) || Asked(o.Later)).Select(contract));
        return response;
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<AcceptCookOnceResponse> AcceptCookOnce(AcceptCookOnceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (firstId, laterId) = (Id(request.FirstEntryId), Id(request.LaterEntryId));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (first, later) = await LockAsync(firstId, laterId, ct);
        if (!settings.Get(MiseSettings.OfferCookOnce)) throw RpcErrors.FailedPrecondition("Cooking once for two nights is turned off in Settings.");
        if (first.RecipeId is not { } recipeId || later.RecipeId != recipeId) throw RpcErrors.FailedPrecondition(Changed);
        var (offers, contract) = await OffersAsync([recipeId], ct);
        if (offers.FirstOrDefault(o => o.First.Id == firstId && o.Later.Id == laterId) is not { } offer || offer.Etag != request.Etag) throw RpcErrors.FailedPrecondition(Changed);
        var pair = contract(offer);
        pair.Etag = "";

        db.CookOnce.Add(new CookOnceEntity { FirstEntryId = firstId, LaterEntryId = laterId, State = CookOnceEntity.Accepted, Picks = later.Picks, SaidBy = Caller(context), SaidByPersonId = await MyIdAsync(context), SaidAt = clock.GetUtcNow() });
        var entry = await db.MealEntries.FirstAsync(m => m.Id == laterId, ct);
        (entry.Kind, entry.RecipeId, entry.Picks, entry.LeftoversOfEntryId, entry.Title) = (LeftoversKind, null, null, firstId, LeftoversRules.Title(pair.RecipeTitle));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Nobody starts cooking that one now.
        await listeners.WithdrawMealsAsync([laterId]);
        return new AcceptCookOnceResponse { Pair = pair };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<UndoCookOnceResponse> UndoCookOnce(UndoCookOnceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var laterId = Id(request.LaterEntryId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await weekRule.HoldAsync(db, ct);
        var said = await db.CookOnce.FirstOrDefaultAsync(c => c.LaterEntryId == laterId && c.State == CookOnceEntity.Accepted, ct) ?? throw RpcErrors.FailedPrecondition("There's nothing to put back.");
        var (first, later) = await LockAsync(said.FirstEntryId, laterId, ct);
        if (later is not { Kind: LeftoversKind, Status: Planned, Cooked: false } || later.LeftoversOfEntryId != first.Id || first.RecipeId is null || first.Cooked) throw RpcErrors.FailedPrecondition(TooLate);
        if ((await BegunAsync([first, later], ct)).Count > 0) throw RpcErrors.FailedPrecondition(TooLate);

        var entry = await db.MealEntries.FirstAsync(m => m.Id == laterId, ct);
        (entry.Kind, entry.RecipeId, entry.Picks, entry.LeftoversOfEntryId) = (RecipeKind, first.RecipeId, said.Picks, null);
        entry.Title = await db.Recipes.Where(r => r.Id == first.RecipeId).Select(r => r.Title).FirstAsync(ct);
        // Once either list is done, this meal's food is on the first one's: bought there, or still to be.
        if (first.ShoppingWeek != entry.ShoppingWeek && (await ShoppedMarks.ReadAsync(db, [first.ShoppingWeek, entry.ShoppingWeek], ct)).Count > 0) entry.ShoppingWeek = first.ShoppingWeek;
        db.CookOnce.Remove(said);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new UndoCookOnceResponse();
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<DeclineCookOnceResponse> DeclineCookOnce(DeclineCookOnceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (firstId, laterId) = (Id(request.FirstEntryId), Id(request.LaterEntryId));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (first, later) = await LockAsync(firstId, laterId, ct);
        if (first.RecipeId is null || first.RecipeId != later.RecipeId) throw RpcErrors.FailedPrecondition(Changed);
        // Said twice, or by two at once, it's still no.
        await db.InsertMissingAsync(new CookOnceEntity { FirstEntryId = firstId, LaterEntryId = laterId, State = CookOnceEntity.Declined, SaidBy = Caller(context), SaidByPersonId = await MyIdAsync(context), SaidAt = clock.GetUtcNow() }, ct);
        await tx.CommitAsync(ct);
        return new DeclineCookOnceResponse();
    }

    /// <summary>The offers among these recipes' meals from today, and how to say one.</summary>
    private async Task<(IReadOnlyList<OnceOffer> Offers, Func<OnceOffer, CookOncePair> Contract)> OffersAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken ct)
    {
        var today = Today;
        var recipes = (await db.Recipes.AsNoTracking().Include(r => r.Ingredients).Include(r => r.Steps).AsSplitQuery().Where(r => recipeIds.Contains(r.Id)).ToListAsync(ct))
            .Select(r => r.ToContract()).Where(CookOnce.Can).ToDictionary(r => Guid.Parse(r.Id));
        var ids = recipes.Keys.ToList();
        var entries = await db.MealEntries.AsNoTracking().Include(m => m.With).ThenInclude(w => w!.Recipe)
            .Where(m => m.Date >= today && m.Status == Planned && m.Kind == RecipeKind && m.PizzaMm == null && m.RecipeId != null && ids.Contains(m.RecipeId.Value) && !m.Cooked).ToListAsync(ct);
        var eating = await servings.ResolveAsync(entries, ct);
        var later = await servings.LaterAsync([.. entries.Select(e => e.Id)], ct);
        var begun = await BegunAsync(entries, ct);
        var weeks = entries.Select(e => e.ShoppingWeek).Distinct().ToList();
        var shopped = (await ShoppedMarks.ReadAsync(db, weeks, ct)).Keys.ToList();
        var entryIds = entries.Select(e => e.Id).ToList();
        var declined = (await db.CookOnce.AsNoTracking().Where(c => c.State == CookOnceEntity.Declined && entryIds.Contains(c.LaterEntryId)).Select(c => new { c.FirstEntryId, c.LaterEntryId }).ToListAsync(ct))
            .Select(c => (c.FirstEntryId, c.LaterEntryId)).ToHashSet();

        var offers = CookOnce.Offers(entries.Select(e => new OnceMeal(e.Id, e.RecipeId!.Value, e.Date, e.Slot, e.PlacedAt)
        {
            Servings = eating[e.Id].Servings, ExtraToFreeze = e.ExtraToFreeze, LaterServings = later[e.Id].Sum(m => m.Servings),
            Picks = IngredientPicking.Resolve(recipes[e.RecipeId.Value].Ingredients, IngredientPicking.Load(e.Picks))?.Names.ToList() ?? [],
            Weighed = e.WeightGrams is not null, FreezerCook = e.FreezerCook, Begun = begun.Contains(e.Id), ShoppingWeek = e.ShoppingWeek, Shopped = shopped.Contains(e.ShoppingWeek), CookedAhead = e.CookAheadOn,
        }), today, settings.Get(MiseSettings.FridgeDays), settings.Get(MiseSettings.LeftoversLatest), declined);

        var with = entries.ToDictionary(e => e.Id, e => WithTitle(e));
        CookOnceMeal Meal(OnceMeal m) => new() { EntryId = m.Id.ToString(), Date = Weeks.ToText(m.Date), Slot = (MealSlot)m.Slot, Servings = m.Servings, WithTitle = with[m.Id] };
        return (offers, o => new CookOncePair { RecipeId = o.First.RecipeId.ToString(), RecipeTitle = recipes[o.First.RecipeId].Title, First = Meal(o.First), Later = Meal(o.Later), Freeze = o.Freeze, Etag = o.Etag });
    }

    /// <summary>What was accepted, with either meal in these days, and can still be undone.</summary>
    private async Task<IReadOnlyList<CookOncePair>> AcceptedAsync(DateOnly start, DateOnly end, CancellationToken ct)
    {
        var today = Today;
        var ids = await db.CookOnce.Where(c => c.State == CookOnceEntity.Accepted).Join(db.MealEntries, c => c.LaterEntryId, m => m.Id, (c, m) => new { c.FirstEntryId, Later = m })
            .Where(p => p.Later.Kind == LeftoversKind && p.Later.Status == Planned && !p.Later.Cooked && p.Later.LeftoversOfEntryId == p.FirstEntryId && p.Later.Date >= today
                && !p.Later.LeftoversOf!.Cooked && p.Later.LeftoversOf.RecipeId != null
                && ((p.Later.Date >= start && p.Later.Date <= end) || (p.Later.LeftoversOf.Date >= start && p.Later.LeftoversOf.Date <= end)))
            .Select(p => p.Later.Id).ToListAsync(ct);
        if (ids.Count == 0) return [];
        var laters = await db.MealEntries.AsNoTracking().Include(m => m.With).ThenInclude(w => w!.Recipe)
            .Include(m => m.LeftoversOf).ThenInclude(f => f!.Recipe).Include(m => m.LeftoversOf).ThenInclude(f => f!.With).ThenInclude(w => w!.Recipe)
            .Where(m => ids.Contains(m.Id)).AsSplitQuery().ToListAsync(ct);
        List<MealEntryEntity> all = [.. laters.Concat(laters.Select(l => l.LeftoversOf!)).DistinctBy(m => m.Id)];
        var begun = await BegunAsync(all, ct);
        var eating = await servings.ResolveAsync(all, ct);
        var keeps = settings.Get(MiseSettings.FridgeDays);
        CookOnceMeal Meal(MealEntryEntity m) => new() { EntryId = m.Id.ToString(), Date = Weeks.ToText(m.Date), Slot = (MealSlot)m.Slot, Servings = eating[m.Id].Servings, WithTitle = WithTitle(m) };
        return [.. laters.Where(l => !begun.Contains(l.Id) && !begun.Contains(l.LeftoversOfEntryId!.Value))
            .OrderBy(l => l.LeftoversOf!.Date).ThenBy(l => l.Date).ThenBy(l => l.Slot)
            .Select(l => new CookOncePair
            {
                RecipeId = l.LeftoversOf!.RecipeId!.Value.ToString(), RecipeTitle = l.LeftoversOf.Recipe!.Title, First = Meal(l.LeftoversOf), Later = Meal(l),
                Freeze = LeftoversRules.PastFridge(l.LeftoversOf.CookedOn, l.Date, keeps),
            })];
    }

    private static string WithTitle(MealEntryEntity e) => e.With is { } with ? with.Recipe?.Title ?? with.Title : "";

    /// <summary>Those with a cook open, their meal's included, or an early part done.</summary>
    private async Task<IReadOnlySet<Guid>> BegunAsync(IReadOnlyCollection<MealEntryEntity> entries, CancellationToken ct)
    {
        List<Guid> ids = [.. entries.SelectMany(e => new[] { e.Id, e.WithEntryId ?? e.Id }).Distinct()];
        var open = await db.CookSessions.Where(s => s.State == CookSessionEntity.Active && s.MealEntryId != null && ids.Contains(s.MealEntryId.Value)).Select(s => s.MealEntryId!.Value).ToListAsync(ct);
        var parts = await db.MealEntryParts.Where(p => p.DoneAt != null && ids.Contains(p.EntryId)).Select(p => p.EntryId).ToListAsync(ct);
        return entries.Where(e => open.Contains(e.Id) || (e.WithEntryId is { } with && open.Contains(with)) || parts.Contains(e.Id)).Select(e => e.Id).ToHashSet();
    }

    /// <summary>Both, held to the end of the transaction; always taken in one order, so two at once don't wait for each other.</summary>
    private async Task<(MealEntryEntity First, MealEntryEntity Later)> LockAsync(Guid first, Guid later, CancellationToken ct)
    {
        var both = await db.MealEntries.AsNoTracking().Where(m => m.Id == first || m.Id == later).OrderBy(m => m.Id).ForUpdate().ToListAsync(ct);
        return (both.Find(m => m.Id == first) ?? throw RpcErrors.NotFound("Meal"), both.Find(m => m.Id == later) ?? throw RpcErrors.NotFound("Meal"));
    }

    private static Guid Id(string id) => Guid.TryParse(id, out var guid) ? guid : throw RpcErrors.NotFound("Meal");

    private async Task<Guid?> MyIdAsync(ServerCallContext context) => (await foyer.MeAsync(context.GetHttpContext().User, context.CancellationToken))?.Id;

    private static string Caller(ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        return user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    }
}
