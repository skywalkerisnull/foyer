using System.Security.Claims;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Recipes;
using Mise.Server.Data;
using Mise.Server.Plans;
using Mise.Server.Household;
using Mise.Server.Infrastructure;

namespace Mise.Server.Cooking;

/// <summary>
/// Reads and guards cook sessions. Every change to a session runs in one transaction that starts with
/// <see cref="BumpAsync"/>, whose row lock serialises concurrent cooks; reads re-plan through <see cref="CookPlanner"/>.
/// </summary>
public sealed class CookSessionStore(MiseDbContext db, PersonDirectory people, TimeProvider clock, ISettings settings, IZones zones, MealServings servings)
{
    public const string FinishedMessage = "This cook session has finished.";

    /// <summary>A session id from a request, or NOT_FOUND.</summary>
    public static Guid ParseId(string id) => Guid.TryParse(id, out var g) ? g : throw RpcErrors.NotFound("Cook session");

    /// <summary>
    /// Bumps the version of an active session, taking its row lock until the transaction ends, and returns the new
    /// version. NOT_FOUND for no such session, FAILED_PRECONDITION for a finished one. Call inside a transaction.
    /// </summary>
    public async Task<long> BumpAsync(Guid id, CancellationToken ct)
    {
        // Read back while its row is held by the change, so it's this one's own.
        if (await db.CookSessions.Where(s => s.Id == id && s.State == CookSessionEntity.Active).ExecuteUpdateAsync(u => u.SetProperty(s => s.Version, s => s.Version + 1), ct) == 1)
            return await db.CookSessions.Where(s => s.Id == id).Select(s => s.Version).SingleAsync(ct);
        if (await db.CookSessions.AnyAsync(s => s.Id == id, ct)) throw RpcErrors.FailedPrecondition(FinishedMessage);
        throw RpcErrors.NotFound("Cook session");
    }

    /// <summary>
    /// Adds the caller to the session's cooks unless they are one already (tracked, not saved), and returns their
    /// person. Inside a transaction the caller's person must already exist: call
    /// <see cref="PersonDirectory.EnsureCallerAsync"/> before opening it, since a first sign-in opens its own.
    /// </summary>
    public async Task<PersonEntity> JoinAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        var person = await people.EnsureCallerAsync(user, ct);
        var joined = db.CookSessionCooks.Local.Any(c => c.SessionId == id && c.PersonId == person.Id)
            || await db.CookSessionCooks.AnyAsync(c => c.SessionId == id && c.PersonId == person.Id, ct);
        if (!joined) db.CookSessionCooks.Add(new CookSessionCookEntity { SessionId = id, PersonId = person.Id, JoinedAt = clock.GetUtcNow() });
        return person;
    }

    /// <summary>The session as the API returns it, its plan worked out afresh. State past the plan's counts is ignored.</summary>
    public async Task<CookSession> ContractAsync(Guid id, CancellationToken ct)
    {
        var session = await db.CookSessions.AsNoTracking()
            .Include(s => s.Cooks).Include(s => s.Steps).Include(s => s.Ticks).Include(s => s.Timers).Include(s => s.Dishes).Include(s => s.Lines).Include(s => s.Pizzas).ThenInclude(p => p.Toppings)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw RpcErrors.NotFound("Cook session");
        return (await ContractsAsync([session], ct))[0];
    }

    /// <summary>
    /// The session's plan as it stands now, worked out afresh from the current recipe: what step numbers and
    /// ingredient indexes a change is checked against. NOT_FOUND for no such session.
    /// </summary>
    public async Task<CookPlan> PlanAsync(Guid id, CancellationToken ct)
    {
        var session = await db.CookSessions.AsNoTracking().Include(s => s.Dishes).Include(s => s.Lines).Include(s => s.Pizzas).ThenInclude(p => p.Toppings).Include(s => s.Steps).AsSplitQuery().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw RpcErrors.NotFound("Cook session");
        var sources = For(session, await SourcesAsync([session], ct), await AheadAsync([session], ct));
        return Plan(session, sources, (await DaysAsync([session], sources, ct)).GetValueOrDefault(session.Id), clock.GetUtcNow());
    }

    /// <summary>
    /// Active sessions started lately, newest first: how lately is the home's setting. One over days is listed until the part it's at, or rests before, has been over
    /// that long. Older ones still open by id.
    /// </summary>
    public async Task<IReadOnlyList<CookSession>> ListActiveAsync(CancellationToken ct)
    {
        var since = clock.GetUtcNow() - TimeSpan.FromHours(settings.Get(MiseSettings.CooksListed));
        var begun = AfterAWait();
        var sessions = await db.CookSessions.AsNoTracking()
            .Where(s => s.State == CookSessionEntity.Active && (s.CreatedAt >= since || s.ServeTime >= since || begun.Contains(s.Id)))
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id)
            .Include(s => s.Cooks).Include(s => s.Steps).Include(s => s.Ticks).Include(s => s.Timers).Include(s => s.Dishes).Include(s => s.Lines).Include(s => s.Pizzas).ThenInclude(p => p.Toppings)
            .AsSplitQuery()
            .ToListAsync(ct);
        return [.. sessions.Zip(await ContractsAsync(sessions, ct)).Where(s => s.First.CreatedAt >= since || s.First.ServeTime >= since || CookOverDays.GoingSince(s.Second.Plan, since)).Select(s => s.Second)];
    }

    /// <summary>The active cooks with no planned meal that are resting between parts, as at <paramref name="now"/>. A planned meal is reminded of as itself.</summary>
    public async Task<IReadOnlyList<CookSession>> RestingAloneAsync(DateTimeOffset now, CancellationToken ct, Guid? only = null)
    {
        var begun = AfterAWait();
        var sessions = await db.CookSessions.AsNoTracking()
            .Where(s => s.State == CookSessionEntity.Active && s.MealEntryId == null && (only == null || s.Id == only) && begun.Contains(s.Id))
            .Include(s => s.Cooks).Include(s => s.Steps).Include(s => s.Ticks).Include(s => s.Timers).Include(s => s.Dishes).Include(s => s.Lines).Include(s => s.Pizzas).ThenInclude(p => p.Toppings)
            .AsSplitQuery()
            .ToListAsync(ct);
        return [.. (await ContractsAsync(sessions, ct, now)).Where(s => s.Resting)];
    }

    /// <summary>The active sessions with a long wait begun in any of their recipes, as near as the database can say: something's done, and a recipe has one.</summary>
    private IQueryable<Guid> AfterAWait() => db.CookSessions
        .Where(s => s.State == CookSessionEntity.Active && s.Steps.Any(x => x.DoneAt != null)
            && db.Recipes.Any(r => (r.Id == s.RecipeId || s.Dishes.Any(d => d.RecipeId == r.Id)) && r.Steps.Any(x => x.TimingKind == (short)Mise.Contracts.Recipes.V1.StepTimingKind.LongWait)))
        .Select(s => s.Id);

    private async Task<IReadOnlyList<CookSession>> ContractsAsync(IReadOnlyList<CookSessionEntity> sessions, CancellationToken ct, DateTimeOffset? at = null)
    {
        var sources = await SourcesAsync(sessions, ct);
        var now = at ?? clock.GetUtcNow();
        var frozen = await WithFreezerAsync(sessions, ct);
        var days = await DaysAsync(sessions, sources, ct);
        var freeze = await FreezeNowAsync(sessions, ct);
        var ahead = await AheadAsync(sessions, ct);
        return sessions.Select(s =>
        {
            var contract = ToContract(s, For(s, sources, ahead), days.GetValueOrDefault(s.Id), now);
            contract.CookedAhead = s.MealEntryId is { } meal && ahead.Contains(meal);
            if (s.MealEntryId is { } entryId && frozen.TryGetValue(entryId, out var with) && with.FinishRecipeId == s.RecipeId) contract.WithFreezer = with.Text;
            contract.FreezeNow.AddRange(freeze(s, s.FrozenAs(sources[s.RecipeId].Recipe.Title)));
            return contract;
        }).ToList();
    }

    /// <summary>What each cook under way has to freeze as it's plated up (<see cref="FreezeNow"/>), as the plan is now: marking its meal cooked freezes the same.</summary>
    private async Task<Func<CookSessionEntity, string, IEnumerable<FreezeNow>>> FreezeNowAsync(IReadOnlyList<CookSessionEntity> sessions, CancellationToken ct)
    {
        List<Guid> meals = [.. sessions.Where(s => s.State == CookSessionEntity.Active && s.MealEntryId is not null).Select(s => s.MealEntryId!.Value)];
        // Its dishes are had with it, whether or not they were cooked in this cook.
        var made = meals.Count == 0 ? [] : await db.MealEntries.AsNoTracking()
            .Where(m => (meals.Contains(m.Id) || (m.WithEntryId != null && meals.Contains(m.WithEntryId.Value))) && m.Status == (short)MealEntryStatus.Planned && !m.Cooked && (m.Kind == (short)MealKind.Recipe || m.PizzaMm != null))
            .OrderBy(m => m.Course).ThenBy(m => m.PlacedAt).ThenBy(m => m.Id)
            .Select(m => new { m.Id, m.WithEntryId, m.ExtraToFreeze, Title = m.PizzaMm != null ? m.MealName != "" ? m.MealName : PizzaRules.Title : m.Recipe != null ? m.Recipe.Title : m.Title }).ToListAsync(ct);
        var later = await servings.LaterAsync([.. made.Select(m => m.Id)], ct);
        return (session, title) =>
        {
            if (session.State != CookSessionEntity.Active) return [];
            // How much extra was said when it started.
            List<FreezeNow> all = session.ExtraToFreeze > 0 ? [new() { Title = title, Portions = session.ExtraToFreeze }] : [];
            if (session.MealEntryId is not { } meal) return all;
            foreach (var m in made.Where(m => m.Id == meal || m.WithEntryId == meal).OrderBy(m => m.Id != meal))
            {
                if (m.Id != meal && m.ExtraToFreeze > 0) all.Add(new() { Title = m.Title, Portions = m.ExtraToFreeze });
                all.AddRange(later[m.Id].Where(l => l is { PastFridge: true, Had: false, Portions: > 0 })
                    .Select(l => new FreezeNow { Title = m.Title, Portions = l.Portions, Date = Weeks.ToText(l.Date), MealEntryId = l.EntryId.ToString() }));
            }

            return all;
        };
    }

    /// <summary>For each session's planned meal that is a freezer meal, what comes out of the freezer and the recipe that finishes it.</summary>
    private async Task<Dictionary<Guid, (Guid? FinishRecipeId, string Text)>> WithFreezerAsync(IReadOnlyList<CookSessionEntity> sessions, CancellationToken ct)
    {
        var entryIds = sessions.Where(s => s.MealEntryId is not null).Select(s => s.MealEntryId!.Value).Distinct().ToList();
        if (entryIds.Count == 0) return [];
        var rows = await db.MealEntries.AsNoTracking()
            .Where(m => entryIds.Contains(m.Id) && m.Kind == (short)MealKind.Freezer && m.FreezerBatch != null)
            .Select(m => new { m.Id, m.FreezerBatch!.FinishRecipeId, m.FreezerBatch.Name, m.FreezerBatch.Part })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => (r.FinishRecipeId, r.Part.Length > 0 ? $"{r.Name} ({r.Part})" : r.Name));
    }

    /// <summary>Every recipe the sessions cook, with its roast guide, by id.</summary>
    private async Task<IReadOnlyDictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)>> SourcesAsync(IReadOnlyList<CookSessionEntity> sessions, CancellationToken ct)
    {
        var sources = new Dictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)>();
        foreach (var recipeId in sessions.SelectMany(s => s.Dishes.Select(d => d.RecipeId).Prepend(s.RecipeId)).Distinct())
        {
            // The recipe can't be missing: deleting it deletes its sessions.
            sources[recipeId] = await CookPlanSource.LoadAsync(db, recipeId, ct) ?? throw RpcErrors.NotFound("Recipe");
        }

        return sources;
    }

    /// <summary>Which of the sessions' meals are cooked ahead of the day they're eaten.</summary>
    private async Task<IReadOnlySet<Guid>> AheadAsync(IReadOnlyList<CookSessionEntity> sessions, CancellationToken ct)
    {
        List<Guid> meals = [.. sessions.Where(s => s.MealEntryId is not null).Select(s => s.MealEntryId!.Value)];
        return meals.Count == 0 ? new HashSet<Guid>() : (await db.MealEntries.Where(m => meals.Contains(m.Id) && m.CookAheadOn != null).Select(m => m.Id).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>The recipes as this session cooks them: a meal cooked ahead has all its cooking done then.</summary>
    private static IReadOnlyDictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)> For(CookSessionEntity s, IReadOnlyDictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)> sources, IReadOnlySet<Guid> ahead) =>
        s.MealEntryId is { } meal && ahead.Contains(meal) ? s.Dishes.Select(d => d.RecipeId).Prepend(s.RecipeId).Distinct().ToDictionary(id => id, id => (CookedAhead.Of(sources[id].Recipe), sources[id].Profile)) : sources;

    /// <summary>For the sessions that go over days: whose usual times they go by, and what their planned meals know of each recipe's parts.</summary>
    private async Task<Dictionary<Guid, SessionDays>> DaysAsync(IReadOnlyList<CookSessionEntity> sessions,
        IReadOnlyDictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)> sources, CancellationToken ct)
    {
        var result = new Dictionary<Guid, SessionDays>();
        foreach (var s in sessions.Where(s => s.Dishes.Select(d => d.RecipeId).Prepend(s.RecipeId).Any(r => LongWait.Splits(sources[r].Recipe))))
        {
            var starter = s.MealEntryId is null && s.StartedBy is { } by ? await db.People.AsNoTracking().Where(p => p.Id == by).Select(p => p.Subject).FirstOrDefaultAsync(ct) : null;
            var entries = await PartEntriesAsync(s, ct);
            var known = await CookOverDays.KnownAsync(db, [.. entries.Values], ct);
            result[s.Id] = new SessionDays(Plans.MealParts.Days(settings, zones.Home, await CookOverDays.CookAsync(db, s.MealEntryId, starter, ct)),
                entries.ToDictionary(e => e.Key, e => (IReadOnlyList<PartKnown>)[.. known[e.Value]]));
        }

        return result;
    }

    private sealed record SessionDays(OverDays Days, IReadOnlyDictionary<Guid, IReadOnlyList<PartKnown>> Known)
    {
        public OverDays For(Guid recipe) => Days with { Known = Known.GetValueOrDefault(recipe) ?? [] };
    }

    /// <summary>The planned meal or dish each of the session's recipes is, by recipe.</summary>
    private async Task<Dictionary<Guid, Guid>> PartEntriesAsync(CookSessionEntity s, CancellationToken ct)
    {
        if (s.MealEntryId is not { } meal) return [];
        // A meal that's only a name cooks one of its dishes as its main.
        var entries = new Dictionary<Guid, Guid>();
        if (s.RecipeServings is null) entries[s.RecipeId] = meal;
        foreach (var dish in await db.MealEntries.AsNoTracking().Where(m => m.WithEntryId == meal && m.RecipeId != null).OrderBy(m => m.PlacedAt).Select(m => new { m.Id, m.RecipeId }).ToListAsync(ct))
            if (dish.RecipeId == s.RecipeId || s.Dishes.Any(d => d.RecipeId == dish.RecipeId)) entries.TryAdd(dish.RecipeId!.Value, dish.Id);
        return entries;
    }

    /// <summary>
    /// Says on the session's planned meal that one of the plan's early parts was done, and when (null: it wasn't after all). Tracked, not saved. Returns the
    /// meal or dish it's of; null when it isn't on the plan.
    /// </summary>
    public async Task<Guid?> SetPartDoneAsync(CookSessionEntity session, CookPlan plan, int part, DateTimeOffset? at, Guid? by, CancellationToken ct)
    {
        if (CookOverDays.Own(plan, part) is not var (dish, number)) return null;
        var entries = await PartEntriesAsync(session, ct);
        foreach (var (recipe, entry) in entries)
        {
            if (dish.Length > 0 ? !(session is { PizzaMm: not null, RecipeServings: null } && recipe == session.RecipeId ? dish == session.TitleOr("") : await db.Recipes.AnyAsync(r => r.Id == recipe && r.Title == dish, ct)) : recipe != session.RecipeId) continue;
            var row = await db.MealEntryParts.FindAsync([entry, (short)number], ct);
            if (row is null && at is null) return entry;
            row ??= db.MealEntryParts.Add(new MealEntryPartEntity { EntryId = entry, Number = (short)number }).Entity;
            (row.DoneAt, row.DoneBy) = (at, at is null ? null : by);
            return entry;
        }

        return null;
    }

    /// <summary>The meals being cooked at this moment: with an active session that isn't resting between parts.</summary>
    public async Task<IReadOnlySet<Guid>> BeingCookedAsync(CancellationToken ct) =>
        (await ActiveOfMealsAsync(null, ct)).Where(s => !s.Session.Resting).Select(s => s.Entity.MealEntryId!.Value).ToHashSet();

    private async Task<IReadOnlyList<(CookSessionEntity Entity, CookSession Session)>> ActiveOfMealsAsync(IReadOnlyCollection<Guid>? meals, CancellationToken ct)
    {
        var active = await db.CookSessions.AsNoTracking().Where(s => s.State == CookSessionEntity.Active && s.MealEntryId != null && (meals == null || meals.Contains(s.MealEntryId.Value)))
            .Include(s => s.Cooks).Include(s => s.Steps).Include(s => s.Ticks).Include(s => s.Timers).Include(s => s.Dishes).Include(s => s.Lines).Include(s => s.Pizzas).ThenInclude(p => p.Toppings).AsSplitQuery().ToListAsync(ct);
        return [.. active.Zip(await ContractsAsync(active, ct))];
    }

    /// <summary>
    /// A cook over days goes with its meal: <paramref name="serve"/> says when each of these is now served. Call inside the transaction that changes them, after saving;
    /// tell the notifier of each returned once it's committed.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, long Version)>> FollowAsync(IReadOnlyDictionary<Guid, DateTimeOffset> serve, CancellationToken ct)
    {
        var changed = new List<(Guid, long)>();
        foreach (var (entity, session) in await ActiveOfMealsAsync([.. serve.Keys], ct))
        {
            var at = serve[entity.MealEntryId!.Value].ToUniversalTime();
            if (session.Plan.Parts.Count == 0 || entity.ServeTime is null || entity.ServeTime == at) continue;
            changed.Add((entity.Id, await BumpAsync(entity.Id, ct)));
            await db.CookSessions.Where(s => s.Id == entity.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ServeTime, at), ct);
        }

        return changed;
    }

    /// <summary>
    /// A meal being cooked is cooked as it now is: its size, its several and what's for everyone, as <paramref name="entry"/> has them. What's done stays done of the same
    /// steps, and a tick stays while everything before it is the same. Its dishes were fixed when it began. Call as <see cref="FollowAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, long Version)>> PizzasChangedAsync(MealEntryEntity entry, CancellationToken ct)
    {
        var id = await db.CookSessions.Where(s => s.State == CookSessionEntity.Active && s.MealEntryId == entry.Id && (s.PizzaMm != null || s.MealName != "")).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        if (id is not { } session) return [];
        var version = await BumpAsync(session, ct);
        var before = await PlanAsync(session, ct);
        await db.Pizzas.Where(p => p.SessionId == session).ExecuteDeleteAsync(ct);
        await db.MealLines.Where(l => l.SessionId == session).ExecuteDeleteAsync(ct);
        db.Pizzas.AddRange(Copies(entry, session));
        db.MealLines.AddRange(LinesOf(entry, session));
        await db.SaveChangesAsync(ct);
        await db.CookSessions.Where(s => s.Id == session).ExecuteUpdateAsync(u => u.SetProperty(s => s.PizzaMm, entry.PizzaMm), ct);
        var after = await PlanAsync(session, ct);

        // Told apart by what they are, not by how much of them.
        static List<string> Lines(CookPlan plan) => [.. plan.Ingredients.Select((t, i) => $"{plan.Pizzas.FirstOrDefault(p => i >= p.FirstIngredient && i < p.FirstIngredient + p.IngredientCount)?.Name}/{t.Name}")];
        List<string> was = Lines(before), now = Lines(after);
        var same = was.Zip(now).TakeWhile(l => l.First == l.Second).Count();
        if (same < was.Count) await db.CookSessionTicks.Where(t => t.SessionId == session && t.IngredientIndex >= same).ExecuteDeleteAsync(ct);

        // A garnish put on or taken off is a step more or less, so those after it have other numbers.
        static List<string> Steps(CookPlan plan) => [.. plan.Steps.Select(s => $"{s.Dish}/{s.RecipeId}/{s.RecipeStepNumber}/{(s.RecipeStepNumber > 0 ? 0 : (int)s.PizzaStep)}")];
        List<string> wasSteps = Steps(before), nowSteps = Steps(after);
        if (!wasSteps.SequenceEqual(nowSteps))
        {
            short? Now(int number) => number >= 1 && number <= wasSteps.Count && nowSteps.IndexOf(wasSteps[number - 1]) is >= 0 and var at ? (short)(at + 1) : null;
            var steps = await db.CookSessionSteps.AsNoTracking().Where(s => s.SessionId == session).ToListAsync(ct);
            await db.CookSessionSteps.Where(s => s.SessionId == session).ExecuteDeleteAsync(ct);
            foreach (var step in steps.Where(s => Now(s.Number) is not null))
                db.CookSessionSteps.Add(new CookSessionStepEntity { SessionId = session, Number = Now(step.Number)!.Value, ClaimedBy = step.ClaimedBy, DoneBy = step.DoneBy, DoneAt = step.DoneAt });
            foreach (var timer in await db.CookSessionTimers.Where(t => t.SessionId == session && t.StepNumber != null).ToListAsync(ct)) timer.StepNumber = Now(timer.StepNumber!.Value);
            await db.SaveChangesAsync(ct);
        }

        return [(session, version)];
    }

    /// <summary>What's for everyone at the meal, as a cook keeps it.</summary>
    public static IEnumerable<MealLineEntity> LinesOf(MealEntryEntity entry, Guid session) => entry.Lines.OrderBy(l => l.Position).Select(l =>
        MealLines.Fill(new MealLineEntity { Id = Guid.CreateVersion7(), SessionId = session, FreezerBatchId = l.FreezerBatchId, Name = l.Name }, MealLines.ToLine(l), l.Position));

    /// <summary>The meal's pizzas as a cook keeps them.</summary>
    public IEnumerable<PizzaEntity> Copies(MealEntryEntity entry, Guid session) => entry.Pizzas.OrderBy(p => p.Position).Select(p =>
    {
        var copy = PizzaRules.Copy(p, clock.GetUtcNow());
        copy.SessionId = session;
        return copy;
    });

    /// <summary>Finishes the cooks resting between parts whose meals are off the plan or had: there's nothing to carry on with. One being cooked is left, as any is. Call as <see cref="FollowAsync"/>.</summary>
    public async Task<IReadOnlyList<(Guid Id, long Version)>> EndRestingAsync(IReadOnlyCollection<Guid> meals, CancellationToken ct)
    {
        var ended = new List<(Guid, long)>();
        foreach (var (entity, session) in await ActiveOfMealsAsync(meals, ct))
        {
            if (!session.Resting) continue;
            ended.Add((entity.Id, await BumpAsync(entity.Id, ct)));
            var now = clock.GetUtcNow();
            await db.CookSessions.Where(s => s.Id == entity.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, CookSessionEntity.Finished).SetProperty(x => x.FinishedAt, now), ct);
        }

        await Help.CookHelpStore.CookIsOverAsync(db, settings, [.. ended.Select(e => e.Item1)], ct);

        return ended;
    }

    private CookPlan Plan(CookSessionEntity s, IReadOnlyDictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)> sources, SessionDays? days, DateTimeOffset now)
    {
        var (recipe, profile) = sources[s.RecipeId];
        var main = new CookPlanInput(recipe, profile, s.RecipeServings ?? s.Servings + s.ExtraToFreeze + s.LaterServings, s.WeightGrams, (Doneness)s.Doneness, s.ServeTime, s.StartTime, now,
            IngredientPicking.Load(s.Picks)) { Heats = new(s.OvenHeats ?? HeatingUp.Usual.Oven, s.AirFryerHeats ?? HeatingUp.Usual.AirFryer), Inches = settings.Inches() };
        if (days is not null) main = main with { Days = days.For(s.RecipeId) };
        main = PizzaCook.Of(main, MealToCook.Of(s));
        IReadOnlyList<CookPlanInput> dishes = [.. s.Dishes.OrderBy(d => d.Position).Select(d => main with
        {
            Days = days?.For(d.RecipeId) ?? main.Days,
            // A roast dish cooks with the weight it started with; one with none (or whose recipe no longer asks) as before.
            Pizza = null, Recipe = sources[d.RecipeId].Recipe, Profile = d.WeightGrams > 0 ? sources[d.RecipeId].Profile : null, Servings = d.Servings,
            WeightGrams = d.WeightGrams,
            Doneness = d.WeightGrams > 0 && sources[d.RecipeId].Profile is { } guide ? RoastCalculator.DonenessOr(guide, (Doneness)d.Doneness) : Doneness.Unspecified,
            Picks = IngredientPicking.Load(d.Picks),
        })];
        var sofar = new CookedSoFar(s.StartPart, s.Steps.Where(x => x.DoneAt is not null).ToDictionary(x => (int)x.Number, x => x.DoneAt!.Value), s.PartStartedAt);
        return days is null ? CookPlanner.Together(main, dishes)
            // A planned meal keeps its day, and the plan says when it's too late for it; one cooked by itself is ready when it's ready.
            : s.MealEntryId is null ? CookPlanner.TogetherWhenReady(main, dishes, sofar) : CookPlanner.Together(main, dishes, sofar);
    }

    private CookSession ToContract(CookSessionEntity s, IReadOnlyDictionary<Guid, (Mise.Contracts.Recipes.V1.Recipe Recipe, RoastProfile? Profile)> sources, SessionDays? days, DateTimeOffset now)
    {
        var recipe = sources[s.RecipeId].Recipe;
        var plan = Plan(s, sources, days, now);

        foreach (var step in s.Steps.Where(x => x.Number >= 1 && x.Number <= plan.Steps.Count))
        {
            var target = plan.Steps[step.Number - 1];
            target.ClaimedByPersonId = step.ClaimedBy?.ToString() ?? "";
            if (step is { DoneBy: not null } or { DoneAt: not null })
            {
                target.DoneByPersonId = step.DoneBy?.ToString() ?? "";
                if (step.DoneAt is { } doneAt) target.DoneTime = Timestamp.FromDateTimeOffset(doneAt);
            }
        }

        var contract = new CookSession
        {
            Id = s.Id.ToString(),
            RecipeId = s.RecipeId.ToString(),
            MealEntryId = s.MealEntryId?.ToString() ?? "",
            Picks = IngredientPicking.Load(s.Picks),
            Title = s.TitleOr(recipe.Title),
            State = (CookSessionState)s.State,
            Plan = plan,
            Version = s.Version,
            StartedByPersonId = s.StartedBy?.ToString() ?? "",
            CreateTime = Timestamp.FromDateTimeOffset(s.CreatedAt),
            FinishTime = s.FinishedAt is { } finished ? Timestamp.FromDateTimeOffset(finished) : null,
            Servings = s.Servings,
            ExtraToFreeze = s.ExtraToFreeze,
            LaterServings = s.LaterServings,
            MarkedCooked = s.MarkedCooked,
            FrozenBatchId = s.FrozenBatchId?.ToString() ?? "",
            Note = s.Note,
            NoteWaitsForRecipeId = s.NoteWaitsFor?.ToString() ?? "",
            Resting = s.State == CookSessionEntity.Active && CookOverDays.Resting(plan),
            ShownEquipment = s.Pizzas.Count > 0 && s.Each.Length == 0 ? Contracts.Recipes.V1.Equipment.PizzaOven : recipe.ShownEquipment,
        };
        contract.Cooks.AddRange(s.Cooks.OrderBy(c => c.JoinedAt).ThenBy(c => c.PersonId)
            .Select(c => new SessionCook { PersonId = c.PersonId.ToString(), JoinTime = Timestamp.FromDateTimeOffset(c.JoinedAt) }));
        contract.TickedIngredients.AddRange(s.Ticks.Where(t => t.IngredientIndex >= 0 && t.IngredientIndex < plan.Ingredients.Count)
            .Select(t => (int)t.IngredientIndex).Order());
        contract.Timers.AddRange(s.Timers
            .Where(t => t.StepNumber is null || (t.StepNumber >= 1 && t.StepNumber <= plan.Steps.Count))
            .OrderBy(t => t.StepNumber is null).ThenBy(t => t.StepNumber).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Select(t => new CookTimer
            {
                Id = t.Id.ToString(),
                StepNumber = t.StepNumber ?? 0,
                Label = t.Label,
                DurationSeconds = t.DurationSeconds,
                AddedSeconds = t.AddedSeconds,
                // DONE is never stored: it is running past its end, worked out here for every reader alike.
                State = CookTimers.StateAt(t, now),
                EndTime = t.EndsAt is { } ends ? Timestamp.FromDateTimeOffset(ends) : null,
                RemainingSeconds = t.State == CookSessionTimerEntity.Paused ? t.RemainingSeconds : 0,
                StartedByPersonId = t.StartedBy?.ToString() ?? "",
            }));
        return contract;
    }
}
