using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Coles;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Infrastructure;
using Mise.Server.Recipes;

namespace Mise.Server.Plans;

/// <summary>The shopping list: a week's, and some days' for <see cref="ShoppingGrpcService"/>. What's got is kept for each meal (ADR-0018), so both read the same records.</summary>
public sealed partial class MealPlanGrpcService
{
    private const string ShoppingTurn = "mise.shopping";

    /// <summary>How long starting again can be undone.</summary>
    public static readonly TimeSpan UndoFor = TimeSpan.FromHours(24);

    public override async Task<GetShoppingListResponse> GetShoppingList(GetShoppingListRequest request, ServerCallContext context) =>
        new() { ShoppingList = await ShoppingListAsync(ShoppingScope.Week(await ParseWeekAsync(request.WeekStart, context.CancellationToken)), context) };

    public override async Task<SetShoppingItemCheckedResponse> SetShoppingItemChecked(SetShoppingItemCheckedRequest request, ServerCallContext context)
    {
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var start = await ParseWeekAsync(request.WeekStart, context.CancellationToken, writes: true);
        await CheckAsync(ShoppingScope.Week(start), request.Keys.Append(request.Key), request.Checked, request.Seen, request.MadeTime, context);
        await tx.CommitAsync(context.CancellationToken);
        return new SetShoppingItemCheckedResponse();
    }

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<SendToColesResponse> SendToColes(SendToColesRequest request, ServerCallContext context)
    {
        if (!coles.Value.Enabled) throw RpcErrors.FailedPrecondition("The Coles integration is turned off.");
        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        var start = await ParseWeekAsync(request.WeekStart, context.CancellationToken, writes: true);
        var (url, lines) = await SendAsync(ShoppingScope.Week(start), request.Again, context);
        await tx.CommitAsync(context.CancellationToken);
        return new SendToColesResponse { Url = url, Lines = { lines } };
    }

    [Authorize(Policy = MisePolicies.Shopping)]
    public override async Task<SetShoppingListShoppedResponse> SetShoppingListShopped(SetShoppingListShoppedRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var start = await ParseWeekAsync(request.WeekStart, ct, writes: true);
        await db.TakeTurnAsync(ShoppingTurn, ct);
        var mark = (await ShoppedMarks.ReadAsync(db, [start], ct)).GetValueOrDefault(start);
        var (now, by, byPerson) = (clock.GetUtcNow(), Caller(context).Subject, await MyIdAsync(context));
        if (!request.Shopped)
        {
            // What "Got everything" ticked goes with its start.
            await db.ShoppingStarts.Where(s => s.WeekStart == start && s.Kind == ShoppingStartEntity.Done && s.UndoneAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.UndoneAt, now).SetProperty(s => s.UndoneBy, by).SetProperty(s => s.UndoneByPersonId, byPerson), ct);
            // One from before there were starts is only ever said not to count.
            if ((await ShoppedMarks.ReadAsync(db, [start], ct)).ContainsKey(start))
                await AddStartAsync(new ShoppingStartEntity { Kind = ShoppingStartEntity.NotDone, WeekStart = start, By = by, ByPersonId = byPerson }, ct);
            await tx.CommitAsync(ct);
            return new SetShoppingListShoppedResponse();
        }

        var via = request.Via switch
        {
            ShoppedVia.Unspecified or ShoppedVia.Done => (short)ShoppedVia.Done,
            // The whole Coles integration is behind a feature flag (ADR-0001); refuse its marker when it's off.
            ShoppedVia.Coles when !coles.Value.Enabled => throw RpcErrors.FailedPrecondition("The Coles integration is turned off."),
            ShoppedVia.Coles => (short)ShoppedVia.Coles,
            _ => throw RpcErrors.Invalid("via", "Say how the shopping was done."),
        };
        // Marking it again keeps when it was first shopped, and only records how (so the Coles extension can mark a week that was done by hand).
        if (mark is null) await FinishAsync(ShoppingScope.Week(start), start, via, request.OnlyTicked, context);
        else if (mark.Number is { } number) await db.ShoppingStarts.Where(s => s.Number == number).ExecuteUpdateAsync(u => u.SetProperty(s => s.Via, via), ct);
        await tx.CommitAsync(ct);
        return new SetShoppingListShoppedResponse();
    }

    // ---- What a list is for ----

    /// <param name="WeekOf">The week whose list a need was on before lists were for days: what old records go by.</param>
    private sealed record Loaded(List<MealEntryEntity> Meals, IReadOnlyList<BuiltItem> Items, IReadOnlyDictionary<Guid, Eating> Eating, IReadOnlyDictionary<Guid, int> ServingsToBuy,
        ILookup<Guid, LeftoversUse> LeftoversOf, Func<MealEntryEntity, bool> Whole, Func<ShoppingNeed, DateOnly> WeekOf);

    private async Task<Loaded> LoadListAsync(ShoppingScope scope, CancellationToken ct)
    {
        var (from, until) = (scope.From, scope.Until);
        // Later meals whose first steps are in these days: this list buys what those steps use.
        var ahead = until.AddDays(LongWait.DaysAhead);
        var wanted = db.MealEntries.AsNoTracking().Where(m => m.Status == Planned);
        // A week's go by the week each meal is bought for, not its date: a meal moved out of a shopped week stays there.
        wanted = scope.IsWeek
            ? wanted.Where(m => m.ShoppingWeek == from || (m.ShoppingWeek > from && (m.CookAheadOn ?? m.Date) <= ahead
                && db.Recipes.Any(r => (r.Id == m.RecipeId || r.Id == m.FreezerBatch!.FinishRecipeId) && r.Steps.Any(s => s.TimingKind == (short)Contracts.Recipes.V1.StepTimingKind.LongWait))))
            : wanted.Where(m => !m.Cooked && m.Date >= from && ((m.CookAheadOn ?? m.Date) <= until || ((m.CookAheadOn ?? m.Date) <= ahead
                && db.Recipes.Any(r => (r.Id == m.RecipeId || r.Id == m.FreezerBatch!.FinishRecipeId) && r.Steps.Any(s => s.TimingKind == (short)Contracts.Recipes.V1.StepTimingKind.LongWait)))));
        var meals = await wanted
            .Include(m => m.Recipe!).ThenInclude(r => r.Ingredients)
            .Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines)
            // A freezer meal's finishing recipe is bought for.
            .Include(m => m.FreezerBatch).ThenInclude(b => b!.FinishRecipe).ThenInclude(r => r!.Ingredients)
            .Include(m => m.TakeawayPlace)
            .Include(m => m.LeftoversOf)
            .Include(m => m.With).ThenInclude(w => w!.Cooks)
            .Include(m => m.Eaters)
            .Include(m => m.Cooks)
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.PlacedAt).ThenBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .AsSplitQuery()
            .ToListAsync(ct);
        var starts = (await weekRule.ReadAsync(db, ct)).Starts;
        var early = await parts.ForAsync(meals, ct);
        var neededOn = early.ToDictionary(p => p.Key, p => parts.NeededOn(p.Value));
        // What a part that's done used isn't bought for the days to come. A week's list keeps it, with the rest of that week.
        var used = scope.IsWeek ? [] : early.ToDictionary(p => p.Key, p => MealParts.Used(p.Value));
        DateOnly WeekFor(MealEntryEntity m, DateOnly? day) => day is { } on && Weeks.StartOf(on, starts) is var week && week < m.ShoppingWeek ? week : m.ShoppingWeek;
        bool Whole(MealEntryEntity m) => scope.IsWeek ? m.ShoppingWeek == from : m.CookedOn <= until;
        bool Buys(MealEntryEntity m, int line)
        {
            var day = neededOn.GetValueOrDefault(m.Id)?.TryGetValue(line, out var on) == true ? on : (DateOnly?)null;
            return scope.IsWeek ? WeekFor(m, day) == from : (day ?? m.CookedOn) <= until && used.GetValueOrDefault(m.Id)?.Contains(line) != true;
        }

        meals.RemoveAll(m => !Whole(m) && !(neededOn.TryGetValue(m.Id, out var on) && on.Keys.Any(line => Buys(m, line))));
        var planned = meals.Where(m => BuysItsOwn(m) || (m.Kind == RecipeKind && m.RecipeId != null)).ToList();
        var plannedIds = planned.Select(m => m.Id).ToList();
        // A freezer meal buys only what finishes it, for its servings; never leftovers.
        var finishing = meals.Where(m => m.Kind == FreezerKind && m.FreezerBatch?.FinishRecipe is not null).ToList();
        var leftovers = await db.MealEntries.AsNoTracking().Include(m => m.Pizzas)
            .Where(m => m.Status == Planned && m.Kind == LeftoversKind && m.LeftoversOfEntryId != null && plannedIds.Contains(m.LeftoversOfEntryId.Value))
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.CreatedAt)
            .ToListAsync(ct);
        var eating = await servings.ResolveAsync([.. meals, .. leftovers.Where(l => meals.All(m => m.Id != l.Id))], ct);
        var servingsToBuy = ShoppingSources.ServingsToBuy(from, planned.Concat(finishing).Concat(leftovers).Select(m => new ShoppingCandidate(
            m.Id, BuysItsOwn(m) ? MealKind.Recipe : (MealKind)m.Kind, (MealEntryStatus)m.Status, m.Kind == LeftoversKind ? m.ShoppingWeek : from, m.LeftoversOfEntryId, m.Kind == FreezerKind ? MealServings.FinishServings(m, eating[m.Id]) : eating[m.Id].Servings,
            m.ExtraToFreeze, Finished: m.Kind == FreezerKind && m.FreezerBatch?.FinishRecipe is not null, Pizza: m.PizzaMm is not null)));
        var leftoversOf = leftovers.ToLookup(r => r.LeftoversOfEntryId!.Value,
            r => new LeftoversUse { EntryId = r.Id.ToString(), Date = Weeks.ToText(r.Date), Servings = eating[r.Id].Servings, Pizzas = { PizzaRules.Leftovers(r) } });
        // What's for everyone goes by who's eating it, that day and later: not by the extra of the main that's frozen, nor by the rest of a batch. So one from the freezer has it bought too.
        var linesFor = meals.Where(m => m.Kind != LeftoversKind && m.Lines.Count > 0).ToDictionary(m => m.Id, m => m.PizzaMm is null ? MealServings.LinesFor(m, eating[m.Id]) + leftoversOf[m.Id].Sum(l => l.Servings) : Math.Max(1, m.Pizzas.Sum(p => p.Count)));
        var products = new Products.ProductChooser(await db.ProductLinks.AsNoTracking().ToListAsync(ct));

        // A meal nobody is home for buys nothing.
        var items = ShoppingListBuilder.BuildParts(meals.Where(m => servingsToBuy.GetValueOrDefault(m.Id) > 0 || linesFor.GetValueOrDefault(m.Id) > 0).SelectMany(ToBuy), products, Products.ProductPacks.Tablespoon(settings.Get(MiseSettings.Measures)));
        var byId = meals.ToDictionary(m => m.Id.ToString());
        return new Loaded(meals, items, eating, servingsToBuy, leftoversOf, Whole, n => WeekFor(byId[n.Entry], n.Early ? n.Day : null));

        // A meal with lines of its own, or that makes several, is bought for whatever its kind: sandwiches have no recipe.
        static bool BuysItsOwn(MealEntryEntity m) => m.PizzaMm is not null || (m.Kind != LeftoversKind && m.Kind != FreezerKind && m.Lines.Count > 0);

        IEnumerable<ShoppingListBuilder.PlannedRecipe> ToBuy(MealEntryEntity m)
        {
            if (servingsToBuy.GetValueOrDefault(m.Id) > 0 && (m.Recipe ?? m.FreezerBatch?.FinishRecipe) is { } source)
            {
                var recipe = source.ToContract();
                yield return new ShoppingListBuilder.PlannedRecipe(recipe.Title, recipe.Servings, servingsToBuy[m.Id], recipe.Ingredients, m.Id.ToString(), source.Id,
                    m.Recipe is null ? null : IngredientPicking.Load(m.Picks))
                {
                    Buys = neededOn.ContainsKey(m.Id) ? line => Buys(m, line) : null, On = m.CookedOn, EarlierOn = neededOn.GetValueOrDefault(m.Id),
                    Scale = m.PizzaMm is { } mm ? (decimal)PizzaAmounts.DoughScale(m.Pizzas.Sum(p => p.Count), mm, source.Bases, source.BaseMm, source.Servings) : null,
                };
            }

            // What's for everyone that isn't a recipe: for each person, or for each of the several made.
            if (Whole(m) && linesFor.GetValueOrDefault(m.Id) is > 0 and var many && m.Lines.Where(l => !l.Make && l.FreezerBatchId is null).OrderBy(l => l.Position).Select(l => MealLines.ToLine(l)).ToList() is { Count: > 0 } lines)
                yield return new ShoppingListBuilder.PlannedRecipe(PizzaRules.TitleOf(m), 1, many, lines, m.Id.ToString()) { On = m.CookedOn };

            // Toppings are for the day itself, whenever the dough is made.
            if (m.PizzaMm is { } size && Whole(m))
                yield return new ShoppingListBuilder.PlannedRecipe(PizzaRules.TitleOf(m), 1, 1,
                    [.. m.Pizzas.OrderBy(p => p.Position).SelectMany(p => PizzaAmounts.Toppings(PizzaRules.ToToppings(p).Where(t => !MealLines.IsDish(t)), p.WrittenMm, size, p.Count))], m.Id.ToString()) { On = m.CookedOn };
        }
    }

    // ---- What's been got of it ----

    private sealed record Read(Loaded List, IReadOnlyList<CoveredItem> Items, IReadOnlyList<ShoppingStartEntity> Starts, DateTimeOffset? Fresh, IReadOnlyList<ShoppingGotEntity> Got,
        Func<BuiltItem, ShoppingNeed, bool> HasOld, IReadOnlyList<SentPacks> Sent);

    /// <summary>Moving a meal isn't planning it.</summary>
    private static DateTimeOffset PlannedAt(MealEntryEntity m) => m.MovedFrom is null ? m.PlacedAt : m.CreatedAt;

    private async Task<Read> ReadListAsync(ShoppingScope scope, CancellationToken ct)
    {
        var list = await LoadListAsync(scope, ct);
        var needs = list.Items.SelectMany(i => i.Needs).ToList();
        var ids = list.Meals.Select(m => m.Id).ToList();
        var starts = await db.ShoppingStarts.AsNoTracking().OrderBy(s => s.Number).ToListAsync(ct);
        var undone = starts.Where(s => s.UndoneAt is not null).Select(s => s.Number).ToHashSet();
        var fresh = starts.Where(s => s.Kind == ShoppingStartEntity.Fresh && s.UndoneAt is null).Max(s => (DateTimeOffset?)s.At);
        bool Counts(int? made, int? cleared) => (made is null || !undone.Contains(made.Value)) && (cleared is null || undone.Contains(cleared.Value));

        // All that was bought with something for these meals, as the packs were for all of it.
        var presses = db.ShoppingGot.Where(g => ids.Contains(g.EntryId)).Select(g => g.Press);
        var got = (await db.ShoppingGot.AsNoTracking().Where(g => presses.Contains(g.Press)).ToListAsync(ct)).Where(g => Counts(g.FromStart, g.ClearedBy)).ToList();
        var (first, last) = needs.Count == 0 ? (scope.From, scope.Until) : (needs.Min(n => n.Day), needs.Max(n => n.Day));
        var home = (await db.ShoppingHome.AsNoTracking().Where(h => h.UntilDate >= first && h.FromDate <= last).OrderBy(h => h.Id).ToListAsync(ct)).Where(h => Counts(h.FromStart, h.ClearedBy)).ToList();

        // Records from before they were kept by meal: by week, and with no amounts.
        var weekOf = needs.Select(n => n.Key).Zip(needs.Select(list.WeekOf)).ToDictionary(n => n.First, n => n.Second);
        // A later meal whose early part is on this list has the rest on its own week's, and what was ticked or sent there is that list's.
        List<DateOnly> weeks = scope.IsWeek ? [scope.From] : [.. weekOf.Values.Distinct()];
        var ticks = (await db.ShoppingChecks.AsNoTracking().Where(c => weeks.Contains(c.WeekStart)).ToListAsync(ct)).ToDictionary(c => (c.WeekStart, c.ItemKey));
        var plannedAt = list.Meals.ToDictionary(m => m.Id.ToString(), PlannedAt);
        var began = ticks.Count == 0 ? default : await db.ShoppingBegan.Select(b => b.At).SingleAsync(ct);
        var unticked = got.Where(g => g.Needed).Select(g => (g.EntryId.ToString(), g.Ingredient, g.Early)).ToHashSet();
        bool Since(ShoppingNeed n) => unticked.Contains((n.Entry, n.Ingredient, n.Early));
        var keys = new Dictionary<NeedKey, string>();
        var oldSends = await db.ColesSends.AsNoTracking().Where(s => weeks.Contains(s.WeekStart)).ToListAsync(ct);
        // What a week's list had on it, whichever days this one is for.
        var whole = new Dictionary<DateOnly, Loaded>();
        foreach (var week in ticks.Keys.Select(k => k.WeekStart).Concat(oldSends.Select(s => s.WeekStart)).Distinct())
            whole[week] = scope.IsWeek && week == scope.From ? list : await LoadListAsync(ShoppingScope.Week(week), ct);
        if (!scope.IsWeek)
            foreach (var need in ticks.Keys.Select(k => k.WeekStart).Distinct().SelectMany(w => whole[w].Items).SelectMany(i => i.Needs, (i, n) => (i.Item.Key, Need: n.Key))) keys[need.Need] = need.Key;

        OldTick? Tick(BuiltItem item, ShoppingNeed n) => !Since(n) && ticks.GetValueOrDefault((weekOf[n.Key], scope.IsWeek ? item.Item.Key : keys.GetValueOrDefault(n.Key, item.Item.Key))) is { } tick
            ? new OldTick(tick.Checked, tick.CheckedAt, plannedAt[n.Entry] <= (tick.CheckedAt > began ? tick.CheckedAt : began)) : null;

        var pantry = await db.PantryItems.AsNoTracking().OrderBy(p => p.Location).ToListAsync(ct);
        var garden = (short)Contracts.Pantry.V1.PantryLocation.Garden;
        var checks = new Pantry.ShoppingChecks(
            pantry.Where(p => p.Location != garden || p.InSeason).Select(p => (p.Name, Pantry.PantryGrpcService.LocationName(p.Location))),
            pantry.Where(p => p.Location == garden && !p.InSeason).Select(p => p.Name),
            Pantry.PantryStaples.Default);

        var covered = ShoppingCover.Apply(list.Items, checks.Classify,
            [.. got.Where(g => !g.Needed).Select(g => new GotFor(g.Press, new NeedKey(g.EntryId.ToString(), g.Ingredient, g.Early, g.Unit), g.Quantity, g.At))],
            [.. home.Select(h => new SaidAtHome(h.Ingredient, h.FromDate, h.UntilDate, (HomeAnswer)h.Answer, h.At))], fresh, new OldRecords(Tick));

        // What went to Coles for any of these meals, unless it was all sent again since.
        var trolley = db.ShoppingSends.AsNoTracking().Where(s => s.SentTo == ShoppingSendEntity.Trolley);
        var mine = db.ShoppingSendShares.Where(s => ids.Contains(s.EntryId)).Select(s => s.SendId);
        var touching = trolley.Where(s => mine.Contains(s.Id)).Select(s => s.Press);
        var sends = await trolley.Include(s => s.Shares).Where(s => touching.Contains(s.Press)).ToListAsync(ct);
        var alsoFor = sends.SelectMany(s => s.Shares).Select(s => s.EntryId).Distinct().ToList();
        var again = (await trolley.Where(s => s.Again && s.Shares.Any(x => alsoFor.Contains(x.EntryId))).Select(s => new { s.Press, s.At, For = s.Shares.Select(x => x.EntryId).ToList() }).ToListAsync(ct))
            .GroupBy(s => s.Press).Select(g => (Press: g.Key, At: g.Max(s => s.At), For: g.SelectMany(s => s.For).ToHashSet())).ToList();
        var forgotten = sends.GroupBy(s => s.Press).Where(g => again.Exists(a => a.Press != g.Key && a.At > g.Max(s => s.At) && g.SelectMany(s => s.Shares).Any(s => a.For.Contains(s.EntryId)))).Select(g => g.Key).ToHashSet();
        var there = alsoFor.Count == 0 ? [] : (await db.MealEntries.Where(m => alsoFor.Contains(m.Id) && m.Status == Planned).Select(m => m.Id).ToListAsync(ct)).ToHashSet();
        var onList = ids.ToHashSet();
        List<SentPacks> sent = [.. sends.Where(s => !forgotten.Contains(s.Press) && s.Shares.Exists(x => onList.Contains(x.EntryId))).Select(s => new SentPacks(s.Stockcode, s.Name, s.Quantity, s.At,
            s.Shares.Where(x => there.Contains(x.EntryId)).ToDictionary(x => new NeedKey(x.EntryId.ToString(), x.Ingredient, x.Early, x.Unit), x => x.Quantity)))];

        if (oldSends.Count > 0)
        {
            var since = (await trolley.Where(s => s.Again).SelectMany(s => s.Shares, (s, x) => new { s.At, x.EntryId }).Join(db.MealEntries.Where(m => weeks.Contains(m.ShoppingWeek)), x => x.EntryId, m => m.Id, (x, m) => new { x.At, m.ShoppingWeek })
                .ToListAsync(ct)).GroupBy(x => x.ShoppingWeek).ToDictionary(g => g.Key, g => g.Max(x => x.At));
            oldSends.RemoveAll(s => since.TryGetValue(s.WeekStart, out var at) && at > s.SentAt);
        }

        // They say how many packs went for the week, so what they were for is worked out: all of it there was by then, as much as it is now.
        sent.AddRange(oldSends.Select(s =>
        {
            var then = whole[s.WeekStart];
            var placed = then.Meals.ToDictionary(m => m.Id.ToString(), PlannedAt);
            return new SentPacks(s.Stockcode, s.Name, s.Quantity, s.SentAt, then.Items.Where(i => ColesTrolleyLink.CodeOf(i.Item) == s.Stockcode).SelectMany(i => i.Needs)
                .Where(n => placed[n.Entry] <= s.SentAt).DistinctBy(n => n.Key).ToDictionary(n => n.Key, n => n.Quantity), ByWeek: true);
        }));

        return new Read(list, covered, starts, fresh, got, (item, n) => Tick(item, n) is { Checked: true, Covers: true }, sent);
    }

    /// <summary>A list as it's read, by anyone.</summary>
    internal async Task<ShoppingList> ShoppingListAsync(ShoppingScope scope, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = await ReadListAsync(scope, ct);
        var (meals, eating) = (read.List.Meals, read.List.Eating);
        var warnings = await servings.WarningsAsync(meals, eating, ct);
        var list = new ShoppingList { WeekStart = scope.IsWeek ? Weeks.ToText(scope.From) : "", FromDate = Weeks.ToText(scope.From), UntilDate = Weeks.ToText(scope.Until) };
        var me = Caller(context).Subject;
        var liked = await LikedAsync(meals, ct);
        var ready = await ReadyAsync(meals, ct);
        list.Meals.AddRange(meals.Select(m => new ShoppingMeal
        {
            Entry = ToContract(m, me, m.Kind == RecipeKind || m.PizzaMm is not null ? read.List.LeftoversOf : null, eating[m.Id], warnings[m.Id], liked(m), null, ready),
            ServingsToBuy = read.List.ServingsToBuy.GetValueOrDefault(m.Id),
            EarlyPartOnly = !read.List.Whole(m),
        }));
        await SayMeatAsync(list, read.List, ct);
        if (scope.IsWeek && (await ShoppedMarks.ReadAsync(db, [scope.From], ct)).GetValueOrDefault(scope.From) is { } shopped)
        {
            list.ShoppedTime = Timestamp.FromDateTimeOffset(shopped.At);
            list.ShoppedVia = (ShoppedVia)shopped.Via;
        }

        // A week's mark has its own way back.
        if (read.Starts.LastOrDefault(s => s.UndoneAt is null && s.WeekStart is null) is { } start && start.At > clock.GetUtcNow() - UndoFor) list.Start = ToContract(start);

        // Whoever does the shopping pushes the list to Coles; others only look.
        if (coles.Value.Enabled && context.GetHttpContext().User.May(MisePolicies.Shopping)) list.ColesTrolley = Trolley(read, again: false);
        list.Items.AddRange(read.Items.Select(i => i.Item));
        if (coles.Value.Enabled)
            foreach (var product in list.Items.Select(i => i.Product).Where(p => p is { Store: Contracts.Products.V1.Store.Coles })) product.ImageUrl = Coles.FoundProduct.Photo(product.Stockcode);
        return list;
    }

    /// <summary>Which meals' meat can be weighed, and which item it is (<see cref="RoastMeat"/>).</summary>
    private async Task SayMeatAsync(ShoppingList list, Loaded loaded, CancellationToken ct)
    {
        var roasts = loaded.Meals.Where(m => m.Kind == RecipeKind && m is { Recipe: not null, PizzaMm: null, Cooked: false }).ToDictionary(m => m.Id.ToString());
        if (roasts.Count == 0) return;
        var recipes = roasts.Values.Select(m => m.RecipeId!.Value).Distinct().ToList();
        // As CookPlanner.NeedsWeight.
        var guides = await db.Recipes.AsNoTracking().Where(r => recipes.Contains(r.Id) && (r.RoastProfileId != null || r.Steps.Any(s => s.TimingKind == (short)Contracts.Recipes.V1.StepTimingKind.PerKg)))
            .Select(r => new { r.Id, Name = db.RoastProfiles.Where(p => p.Id == r.RoastProfileId).Select(p => p.Name).FirstOrDefault() }).ToDictionaryAsync(r => r.Id, r => r.Name ?? "", ct);
        foreach (var meal in list.Meals)
        {
            if (!roasts.TryGetValue(meal.Entry.Id, out var entry) || !guides.TryGetValue(entry.RecipeId!.Value, out var guide)) continue;
            meal.TakesWeight = true;
            if (RoastMeat.Find(IngredientPicking.Used(entry.Recipe!.ToContract().Ingredients, IngredientPicking.Load(entry.Picks)), guide) is not { } meat) continue;
            var key = ShoppingListBuilder.Key(meat.Name);
            meal.MeatKey = loaded.Items.FirstOrDefault(i => i.Needs.Any(n => n.Entry == meal.Entry.Id && n.Ingredient == key))?.Item.Key ?? "";
        }
    }

    private ColesTrolley Trolley(Read read, bool again)
    {
        var most = settings.Get(MiseSettings.MostPacks, Whom.Platform);
        if (again) return ColesTrolleyLink.Build(read.Items, [], most);
        return ColesTrolleyLink.Build(read.Items, read.Sent, most, read.Fresh);
    }

    internal static ShoppingStart ToContract(ShoppingStartEntity start) => new() { Number = start.Number, Kind = (ShoppingStartKind)start.Kind, Time = Timestamp.FromDateTimeOffset(start.At), Count = start.Count };

    // ---- Changing it. Each in the caller's transaction. ----

    /// <summary>Ticks items off, or unticks them. Safe to repeat, and for two people at once.</summary>
    internal async Task CheckAsync(ShoppingScope scope, IEnumerable<string> names, bool isChecked, IReadOnlyCollection<string> seen, Timestamp? madeTime, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        string[] keys = [.. names.Select(k => k.Trim()).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (keys.Length == 0 || keys.Any(k => k.Length > 200)) throw RpcErrors.Invalid("key", "Name the item to tick off.");
        if (keys.Length > 500 || seen.Count > 500) throw RpcErrors.Invalid("keys", "That's too many items at once.");
        var shown = new Dictionary<string, IReadOnlyList<ShoppingNeed>>(StringComparer.Ordinal);
        foreach (var text in seen.Where(s => s.Length > 0)) if (ShoppingSeen.Read(text) is { } one) shown[one.Key] = one.Needs; else throw RpcErrors.Invalid("seen", "Look at the list again, then tick it.");

        // Nobody starts the list again meanwhile.
        await db.ShareTurnAsync(ShoppingTurn, ct);
        var read = await ReadListAsync(scope, ct);
        var now = clock.GetUtcNow();
        var made = madeTime?.ToDateTimeOffset() is { } then && then < now && then > now.AddDays(-30) ? then : (DateTimeOffset?)null;
        // One made before a list was unticked, and sent since, was there to be unticked.
        var clearedBy = made is null ? null : read.Starts.FirstOrDefault(s => s.Kind == ShoppingStartEntity.Untick && s.UndoneAt is null && s.At > made)?.Number;
        var at = made ?? (read.Starts.Count > 0 && read.Starts.Max(s => s.At) is var start && start >= now ? start.AddTicks(10) : now);
        var (press, by, byPerson) = (Guid.CreateVersion7(), Caller(context).Subject, await MyIdAsync(context));
        var got = new List<ShoppingGotEntity>();
        var home = new List<ShoppingHomeEntity>();

        foreach (var key in keys)
        {
            var item = read.Items.FirstOrDefault(i => i.Item.Key == key);
            if (isChecked) Tick(item, shown.GetValueOrDefault(key) ?? item?.Built.Needs ?? []);
            else if (item is not null) await UntickAsync(item);
        }

        // A meal can be gone since it was shown.
        var entries = got.Select(g => g.EntryId).Distinct().ToList();
        var there = (await db.MealEntries.Where(m => entries.Contains(m.Id)).OrderBy(m => m.Id).ForKeyShare().Select(m => m.Id).ToListAsync(ct)).ToHashSet();
        await db.BulkInsertAsync(got.Where(g => there.Contains(g.EntryId)), ct);
        await db.BulkInsertAsync(home, ct);

        void Tick(CoveredItem? item, IReadOnlyList<ShoppingNeed> needs)
        {
            if (item?.TicksAsHome == true)
            {
                Say(needs, HomeAnswer.Have);
                return;
            }

            var met = item?.Needs.Where(n => n.Met && (n.GotAt is null || n.ByOld || !(n.GotAt < read.Fresh))).Select(n => n.Need.Key).ToHashSet() ?? [];
            got.AddRange(needs.Where(n => !met.Contains(n.Key)).Select(n => new ShoppingGotEntity
            {
                Press = press, EntryId = Guid.Parse(n.Entry), Ingredient = n.Ingredient, Early = n.Early, Unit = n.Unit, Quantity = n.Quantity, At = at, By = by, ByPersonId = byPerson, ClearedBy = clearedBy,
            }));
        }

        async Task UntickAsync(CoveredItem item)
        {
            var rows = read.Got.Where(g => !g.Needed && g.At <= at && item.Needs.Any(n => Same(g, n.Need))).ToList();
            // This shop's first; what was got before it only once there's none of this one's.
            if (rows.Exists(g => !(g.At < read.Fresh))) rows.RemoveAll(g => g.At < read.Fresh);
            var ids = rows.Select(g => g.Id).ToList();
            if (ids.Count > 0) await db.ShoppingGot.Where(g => ids.Contains(g.Id)).ExecuteDeleteAsync(ct);
            got.AddRange(Unticked(item, read, press, at, by, byPerson, null));
            // Said at home, or taken to be: it needs buying after all.
            if (item.Needs.Any(n => n.Home == HomeAnswer.Have || (item.Item.Check != ShoppingItemCheck.Unspecified && n.Home != HomeAnswer.Need))) Say(item.Built.Needs, HomeAnswer.Need);
        }

        void Say(IReadOnlyList<ShoppingNeed> needs, HomeAnswer answer)
        {
            if (needs.Count == 0) return;
            var (first, last) = (needs.Min(n => n.Day), needs.Max(n => n.Day));
            home.AddRange(needs.Select(n => n.Ingredient).Distinct(StringComparer.Ordinal).Select(i => new ShoppingHomeEntity
            {
                Ingredient = i, FromDate = first < scope.From ? first : scope.From, UntilDate = last > scope.Until ? last : scope.Until, Answer = (short)answer, At = at, By = by, ByPersonId = byPerson, ClearedBy = clearedBy,
            }));
        }
    }

    private static bool Same(ShoppingGotEntity got, ShoppingNeed need) => got.Ingredient == need.Ingredient && got.Early == need.Early && got.EntryId.ToString() == need.Entry;

    /// <summary>Says that what an old record covers of an item wasn't got: the old record itself is never changed.</summary>
    private static IEnumerable<ShoppingGotEntity> Unticked(CoveredItem item, Read read, Guid press, DateTimeOffset at, string by, Guid? byPerson, int? from) =>
        item.Built.Needs.Where(n => read.HasOld(item.Built, n)).DistinctBy(n => (n.Entry, n.Ingredient, n.Early))
            .Select(n => new ShoppingGotEntity { Press = press, EntryId = Guid.Parse(n.Entry), Ingredient = n.Ingredient, Early = n.Early, Unit = n.Unit, Needed = true, At = at, By = by, ByPersonId = byPerson, FromStart = from });

    /// <summary>Adds a start, after everything that's there: what was done before it and after it is told by time.</summary>
    private async Task<ShoppingStartEntity> AddStartAsync(ShoppingStartEntity start, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        DateTimeOffset?[] last = [await db.ShoppingStarts.MaxAsync(s => (DateTimeOffset?)s.At, ct), await db.ShoppingGot.MaxAsync(s => (DateTimeOffset?)s.At, ct), await db.ShoppingHome.MaxAsync(s => (DateTimeOffset?)s.At, ct), await db.ShoppingSends.MaxAsync(s => (DateTimeOffset?)s.At, ct)];
        start.At = last.Max() is { } latest && latest >= now ? latest.AddTicks(10) : now;
        db.ShoppingStarts.Add(start);
        await db.SaveChangesAsync(ct);
        return start;
    }

    /// <summary>Marks the shopping done; what's still to buy counts as got unless <paramref name="onlyTicked"/>, for as long as the mark stands.</summary>
    internal async Task<ShoppingStartEntity> FinishAsync(ShoppingScope scope, DateOnly? week, short? via, bool onlyTicked, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await db.TakeTurnAsync(ShoppingTurn, ct);
        var read = await ReadListAsync(scope, ct);
        List<CoveredItem> left = onlyTicked ? [] : [.. read.Items.Where(i => Web.ShoppingCheckText.IsToBuy(i.Item))];
        var start = await AddStartAsync(new ShoppingStartEntity { Kind = ShoppingStartEntity.Done, WeekStart = week, Via = via, Count = left.Count, By = Caller(context).Subject, ByPersonId = await MyIdAsync(context) }, ct);
        var press = Guid.CreateVersion7();
        await db.BulkInsertAsync(left.SelectMany(i => i.Left).Select(n => new ShoppingGotEntity
        {
            Press = press, EntryId = Guid.Parse(n.Need.Entry), Ingredient = n.Need.Ingredient, Early = n.Need.Early, Unit = n.Need.Unit, Quantity = n.Need.Quantity, At = start.At, By = start.By, ByPersonId = start.ByPersonId, FromStart = start.Number,
        }), ct);
        return start;
    }

    /// <summary>Unticks everything ticked on this shop, or begins a fresh one.</summary>
    internal async Task<ShoppingStartEntity> StartAgainAsync(ShoppingScope scope, ShoppingStartKind kind, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await db.TakeTurnAsync(ShoppingTurn, ct);
        var read = await ReadListAsync(scope, ct);
        var changing = Changing(read.Items.Select(i => i.Item), kind, settings.Get(MiseSettings.FreshShopKeepsHome));
        if (changing.Count == 0) throw RpcErrors.FailedPrecondition("There's nothing ticked on this list.");
        var start = await AddStartAsync(new ShoppingStartEntity { Kind = (short)kind, Count = changing.Count, By = Caller(context).Subject, ByPersonId = await MyIdAsync(context) }, ct);
        var items = read.Items.Where(i => changing.Contains(i.Item)).ToList();
        var press = Guid.CreateVersion7();
        if (kind == ShoppingStartKind.Unticked)
        {
            var ids = read.Got.Where(g => !g.Needed && !(g.At < read.Fresh) && items.Exists(i => i.Needs.Any(n => Same(g, n.Need)))).Select(g => g.Id).ToList();
            await db.ShoppingGot.Where(g => ids.Contains(g.Id)).ExecuteUpdateAsync(u => u.SetProperty(g => g.ClearedBy, start.Number), ct);
            await db.BulkInsertAsync(items.SelectMany(i => Unticked(i, read, press, start.At, start.By, start.ByPersonId, start.Number)), ct);
        }

        // What's at home is asked again: about everything that was unticked, or everything there is when a fresh shop doesn't remember it.
        var asked = (kind == ShoppingStartKind.Unticked ? items : settings.Get(MiseSettings.FreshShopKeepsHome) ? [] : read.Items.Where(i => i.Needs.Any(n => n.Home != HomeAnswer.Ask)))
            .Where(i => i.Needs.Any(n => n.Home != HomeAnswer.Ask)).SelectMany(i => i.Needs).GroupBy(n => n.Need.Ingredient);
        await db.BulkInsertAsync(asked.Select(g => new ShoppingHomeEntity
        {
            Ingredient = g.Key, FromDate = Least(g.Min(n => n.Need.Day), scope.From), UntilDate = Most(g.Max(n => n.Need.Day), scope.Until), Answer = (short)HomeAnswer.Ask, At = start.At, By = start.By, ByPersonId = start.ByPersonId, FromStart = start.Number,
        }), ct);
        return start;

        static DateOnly Least(DateOnly a, DateOnly b) => a < b ? a : b;
        static DateOnly Most(DateOnly a, DateOnly b) => a > b ? a : b;
    }

    /// <summary>The items starting again would change: what somebody ticked and isn't off the list already. A fresh shop that remembers what's at home leaves those.</summary>
    internal static IReadOnlyList<ShoppingItem> Changing(IEnumerable<ShoppingItem> items, ShoppingStartKind kind, bool keepsHome) =>
        [.. items.Where(i => i is { Checked: true, Answered: true, LeftOff: false } && (kind == ShoppingStartKind.Unticked || !keepsHome || i.GotTime is not null))];

    internal async Task UndoStartAsync(int number, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await db.TakeTurnAsync(ShoppingTurn, ct);
        var start = await db.ShoppingStarts.FirstOrDefaultAsync(s => s.Number == number && s.Kind != ShoppingStartEntity.NotDone && s.WeekStart == null, ct) ?? throw RpcErrors.NotFound("That");
        if (start.UndoneAt is not null) return;
        var now = clock.GetUtcNow();
        if (start.At <= now - UndoFor) throw RpcErrors.FailedPrecondition("That was more than a day ago, so it can't be undone.");
        (start.UndoneAt, start.UndoneBy, start.UndoneByPersonId) = (now, Caller(context).Subject, await MyIdAsync(context));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The address that adds what's still to send, remembered as sent for the meals it's for.</summary>
    internal async Task<(string Url, IReadOnlyList<ColesTrolleyLine> Lines)> SendAsync(ShoppingScope scope, bool again, ServerCallContext context)
    {
        if (!coles.Value.Enabled) throw RpcErrors.FailedPrecondition("The Coles integration is turned off.");
        var ct = context.CancellationToken;
        // One send at a time, so two people pressing at once don't both send the same packs.
        await db.TakeTurnAsync(ShoppingTurn, ct);
        var read = await ReadListAsync(scope, ct);
        var trolley = Trolley(read, again);
        if (trolley.Lines.Count == 0)
            throw RpcErrors.FailedPrecondition(trolley.Sent.Count > 0 ? "It's all been sent to Coles already." : "There's nothing to send to Coles yet.");

        var (press, by, now) = (Guid.CreateVersion7(), Caller(context).Subject, clock.GetUtcNow());
        var byPerson = await MyIdAsync(context);
        if (read.Starts.Count > 0 && read.Starts.Max(s => s.At) is var last && last >= now) now = last.AddTicks(10);
        var needs = read.Items.Where(i => Web.ShoppingCheckText.IsToBuy(i.Item) && ColesTrolleyLink.CodeOf(i.Item) is not null).ToLookup(i => ColesTrolleyLink.CodeOf(i.Item)!, StringComparer.Ordinal);
        db.ShoppingSends.AddRange(trolley.Lines.Select(l => new ShoppingSendEntity
        {
            Press = press, SentTo = ShoppingSendEntity.Trolley, Again = again, Stockcode = l.Stockcode, Name = l.Name, Quantity = l.Quantity, At = now, By = by, ByPersonId = byPerson,
            Shares = [.. needs[l.Stockcode].SelectMany(i => i.Left).Select(n => n.Need).DistinctBy(n => n.Key).Select(n => new ShoppingSendShareEntity { EntryId = Guid.Parse(n.Entry), Ingredient = n.Ingredient, Early = n.Early, Unit = n.Unit, Quantity = n.Quantity })],
        }));
        await db.SaveChangesAsync(ct);
        return (ColesTrolleyLink.Url(trolley.Lines, coles.Value.PartnerHost), trolley.Lines);
    }
}
