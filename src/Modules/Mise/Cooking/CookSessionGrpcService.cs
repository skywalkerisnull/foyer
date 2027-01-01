using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Recipes;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Household;
using Mise.Server.Infrastructure;
using Mise.Server.Notifications;
using Mise.Server.Plans;
using Npgsql;

namespace Mise.Server.Cooking;

/// <summary>
/// Hand-written handlers behind the generated <c>CookSessionService</c> base. Any member may start, join and act on
/// a session (acting on one joins you); marking the meal cooked and freezing on finish are re-checked as parent-only.
/// </summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class CookSessionGrpcService(MiseDbContext db, CookSessionStore store, PersonDirectory people, MealServings servings,
    MealCooking cooking, CookSessionNotifier notifier, Listeners listeners, IZones zones, TimeProvider clock, ISettings settings, MealPreps preps) : CookSessionService.CookSessionServiceBase
{
    private const int MaxCooks = 20;
    private const int MaxFreezePortions = 100;
    private const int MaxNote = RecipeNoteGrpcService.MaxNote;
    private const int MaxAdd = 3600;
    private const int MaxTimerLabel = 40;
    private const int MaxTimerMinutes = 1440;
    // The planned meals with a part done, or not after all, by this call: what was said of it is over.
    private readonly HashSet<Guid> partsOver = [];

    private const string ActiveEntryIndex = "ux_cook_sessions_active_entry";

    public override async Task<StartCookSessionResponse> StartCookSession(StartCookSessionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var user = context.GetHttpContext().User;
        var me = await people.EnsureCallerAsync(user, ct);

        if (request.RecipeId.Length == 0 && request.MealEntryId.Length == 0) throw RpcErrors.Invalid("recipe_id", "Choose a recipe to cook.");
        Guid? recipeId = request.RecipeId.Length == 0 ? null
            : Guid.TryParse(request.RecipeId, out var r) ? r : throw RpcErrors.NotFound("Recipe");

        MealEntryEntity? entry = null, dish = null;
        if (request.MealEntryId.Length > 0)
        {
            var entryId = Guid.TryParse(request.MealEntryId, out var e) ? e : throw RpcErrors.NotFound("Meal");
            entry = await db.MealEntries.AsNoTracking().Include(m => m.Pizzas).ThenInclude(p => p.Toppings).Include(m => m.Lines).Include(m => m.Eaters).Include(m => m.FreezerBatch).Include(m => m.With).FirstOrDefaultAsync(m => m.Id == entryId, ct)
                ?? throw RpcErrors.NotFound("Meal");
            // A freezer meal is cooked by the recipe that finishes it.
            // One that's only a name, by the first of its dishes.
            dish = entry.Kind == (short)MealKind.Note ? await CookPlanSource.OwnAsync(db, cooking, entry, ct) : null;
            var toCook = dish?.RecipeId ?? MealCooking.RecipeToCook(entry);
            if (recipeId is { } given && toCook is not null && toCook != given) throw RpcErrors.Invalid("meal_entry_id", "That meal isn't this recipe.");
            if (entry is not { Status: (short)MealEntryStatus.Planned, Cooked: false } || toCook is null)
                throw RpcErrors.FailedPrecondition("Only a planned recipe meal that isn't cooked yet can be cooked.");
            recipeId = toCook;
        }

        var id = recipeId!.Value;
        var (recipe, profile) = await CookPlanSource.LoadAsync(db, id, ct) ?? throw RpcErrors.NotFound("Recipe");
        var ahead = entry?.CookAheadOn is not null;
        if (ahead) recipe = CookedAhead.Of(recipe);

        // 0 servings: the meal's (when anyone is eating it), else the recipe's. Unset extra: the meal's, else none.
        var eating = request.Servings;
        if (eating == 0 && entry is not null)
        {
            var resolved = (await servings.ResolveAsync([entry], ct))[entry.Id];
            eating = entry.Kind == (short)MealKind.Freezer ? MealServings.FinishServings(entry, resolved) : MealServings.ServingsOf(entry, resolved);
        }
        if (eating <= 0 && request.Servings == 0) eating = recipe.Servings;
        // A pizza meal is cooked for the pizzas made, whoever eats them and whenever.
        var pizza = entry?.PizzaMm is not null;
        var extra = pizza || dish is not null ? 0 : request.HasExtraToFreeze ? request.ExtraToFreeze : entry?.ExtraToFreeze ?? 0;
        // And enough for its leftovers on later days, as it's bought for.
        var later = entry is null || pizza || dish is not null ? 0 : Math.Clamp(100 - eating - extra, 0, (await servings.LaterAsync([entry.Id], ct))[entry.Id].Sum(m => m.Servings));

        var now = clock.GetUtcNow();
        DateTimeOffset? serve = request.ServeTime?.ToDateTimeOffset();
        DateTimeOffset? start = request.StartTime?.ToDateTimeOffset();
        var own = dish ?? entry;
        int? recipeServings = dish is null ? null : await CookPlanSource.DishServingsAsync(servings, dish, eating, ct);
        var picks = request.Picks ?? IngredientPicking.Load(own?.Picks);
        var liked = await RoastsLiked.ForAsync(db, settings, entry?.Id, context.GetHttpContext(), ct);
        var (grams, doneness) = CookPlanSource.RoastOr(request.WeightGrams, request.Doneness, own, recipe, profile, liked);
        var input = new CookPlanInput(recipe, profile, recipeServings ?? eating + extra + later, grams, doneness, serve, start, now, picks) { Heats = HeatingUp.Of(settings), Inches = settings.Inches() };
        // Cooked alone it's only the recipe; a pizza meal's is still its pizzas.
        var whole = entry is not null && (pizza || !request.OnlyThisRecipe);
        var linesFor = whole && entry!.Lines.Count > 0 ? await CookPlanSource.LinesForAsync(servings, entry, recipe, request.Servings, ct) : 0;
        if (whole) input = PizzaCook.Of(input, MealToCook.Of(entry!, linesFor));
        var errors = CookPlanner.Validate(input);
        if (eating is < 1 or > 100) errors["servings"] = "Servings must be between 1 and 100.";
        if (extra is < 0 or > 100) errors["extra_to_freeze"] = "Freeze between 0 and 100 extra portions.";
        if (CookPlanSource.DishPicksProblem(request.DishPicks) is { } dishPicksProblem) errors["dish_picks"] = dishPicksProblem;
        var (extraDishes, extraProblem) = await CookPlanSource.ExtraDishesAsync(db, id, request.ExtraDishes, liked, ct);
        if (extraProblem is not null) errors["extra_dishes"] = extraProblem;
        var cooks = await CooksAsync(request.CookPersonIds, me.Id, ct);
        if (cooks is null) errors["cook_person_ids"] = "Choose cooks from the household.";
        // The meal's dishes (unless this recipe is cooked alone), then those asked for alongside it.
        IReadOnlyList<PlanDish> mealDishes = entry is not null && !request.OnlyThisRecipe ? (await CookPlanSource.DishesAsync(db, servings, entry.Id, liked, ct, request.DishPicks, dish?.Id)).Dishes : [];
        if (ahead) mealDishes = [.. mealDishes.Select(d => d with { Recipe = CookedAhead.Of(d.Recipe) })];
        List<PlanDish> dishes = [.. mealDishes, .. extraDishes];

        // Over days: which part it starts at, and what's over by then.
        var part = 1;
        CookPlan? overDays = null;
        var known = Enumerable.Empty<PartKnown>().ToLookup(_ => Guid.Empty);
        if (errors.Count == 0 && dishes.Select(d => d.Recipe).Prepend(recipe).Any(LongWait.Splits))
        {
            known = await CookOverDays.KnownAsync(db, [own?.Id ?? Guid.Empty, .. mealDishes.Select(d => d.EntryId)], ct);
            var days = MealParts.Days(settings, zones.Home, await CookOverDays.CookAsync(db, entry?.Id, me.Subject, ct));
            input = input with
            {
                Days = days with { Known = [.. known[own?.Id ?? Guid.Empty]] },
                // An early part of a planned meal is for when that's eaten, whether or not they said.
                ServeTime = serve ?? (entry is null ? null : ahead ? (await preps.ReadyAsync([entry.Id], ct)).GetValueOrDefault(entry.Id, preps.StartOf(entry)) : ServeTimes.At(entry.Date, MealParts.ServedAt(entry, settings), zones.Home).ToUniversalTime()),
            };
            List<CookPlanInput> others = [.. dishes.Select(d => CookPlanSource.Input(input, d, eating) with { Days = days with { Known = d.EntryId == Guid.Empty ? [] : [.. known[d.EntryId]] } })];
            if (CookOverDays.Plan(input, others, request.StartPart, start ?? now) is not var (plan, from)) errors["start_part"] = "It hasn't that many parts.";
            else
            {
                (overDays, part) = (plan, from);
                if (part == plan.Steps.Max(s => s.Part) && serve is not null && start is not null) errors["serve_time"] = "Give a serve time or a start time, not both.";
            }
        }
        else if (request.StartPart > 1) errors["start_part"] = "It hasn't that many parts.";

        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        if (entry is not null && await StarterOfActiveAsync(entry.Id, ct) is { } starter)
            throw RpcErrors.FailedPrecondition($"{starter} is already cooking this: join in from the Cook tab.");

        var session = new CookSessionEntity
        {
            Id = Guid.CreateVersion7(),
            RecipeId = id,
            MealEntryId = entry?.Id,
            Servings = eating,
            ExtraToFreeze = extra,
            LaterServings = later,
            PizzaMm = entry?.PizzaMm,
            MealName = whole ? entry!.MealName : "",
            LinesFor = (short)linesFor,
            Each = entry?.Each ?? "",
            RecipeServings = recipeServings,
            WeightGrams = CookPlanner.NeedsWeight(recipe) ? grams : 0,
            Doneness = (short)doneness,
            ServeTime = serve,
            // "Start now" stores the moment, so every read lays the plan on the same clock.
            StartTime = serve is null && start is null ? now : start,
            OvenHeats = input.Heats.Oven,
            AirFryerHeats = input.Heats.AirFryer,
            State = CookSessionEntity.Active,
            Version = 1,
            StartedBy = me.Id,
            CreatedAt = now,
            // Fixed at the start, as the dishes are: changing the meal's picks later doesn't change a cook under way.
            Picks = IngredientPicking.Store(IngredientPicking.Resolve(recipe.Ingredients, picks)),
        };
        if (entry is not null)
        {
            session.Pizzas.AddRange(store.Copies(entry, session.Id));
            if (whole) session.Lines.AddRange(CookSessionStore.LinesOf(entry, session.Id));
        }

        // Joined in the order given, the starter first; a microsecond apart so the order survives the round trip.
        session.Cooks.AddRange(cooks!.Select((person, i) => new CookSessionCookEntity
        {
            SessionId = session.Id, PersonId = person, JoinedAt = now.AddTicks(i * TimeSpan.TicksPerMicrosecond),
        }));
        if (dishes.Count > 0)
        {
            session.Dishes.AddRange(dishes.Select((d, i) => new CookSessionDishEntity
            {
                SessionId = session.Id, Position = (short)i, RecipeId = Guid.Parse(d.Recipe.Id), Servings = d.Cooked(eating),
                Picks = IngredientPicking.Store(IngredientPicking.Resolve(d.Recipe.Ingredients, d.Picks)),
                // A roast dish's weight is fixed now, as its picks are.
                WeightGrams = d.WeightGrams, Doneness = (short)d.Doneness,
            }));
        }

        List<Guid> started = entry is null ? [] : request.OnlyThisRecipe ? [entry.Id] : await db.MealEntries.Where(m => m.Id == entry.Id || m.WithEntryId == entry.Id).Select(m => m.Id).ToListAsync(ct);
        db.CookSessions.Add(session);
        if (overDays is not null) await StartAtAsync(session, overDays, part, start ?? now, now, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ActiveEntryIndex })
        {
            // Someone else started this meal a moment ago.
            db.ChangeTracker.Clear();
            var winner = await StarterOfActiveAsync(entry!.Id, ct) ?? "Someone";
            throw RpcErrors.FailedPrecondition($"{winner} is already cooking this: join in from the Cook tab.");
        }

        await listeners.WithdrawMealsAsync(started);
        return new StartCookSessionResponse { Session = await store.ContractAsync(session.Id, ct) };
    }

    /// <summary>Over days: what's eaten is still eaten then, however early its first part starts; and the parts before the one it starts at are over, here and on the plan.</summary>
    private async Task StartAtAsync(CookSessionEntity session, CookPlan plan, int part, DateTimeOffset startedAt, DateTimeOffset now, CancellationToken ct)
    {
        session.StartPart = (short)part;
        if (part < plan.Steps.Max(s => s.Part))
        {
            session.ServeTime ??= plan.ServeTime.ToDateTimeOffset();
            session.StartTime = null;
            session.PartStartedAt = startedAt.ToUniversalTime();
        }

        foreach (var over in plan.Parts.Where(p => p.Number < part))
        {
            // When it was, if somebody said; else when it was to be, unless that's still to come.
            var ended = over.EndTime.ToDateTimeOffset();
            var at = over.DoneTime?.ToDateTimeOffset() ?? (ended < now ? ended : now);
            session.Steps.AddRange(plan.Steps.Where(s => s.Part == over.Number).Select(s => new CookSessionStepEntity { SessionId = session.Id, Number = (short)s.Number, DoneAt = at }));
            if (over.DoneTime is null) await store.SetPartDoneAsync(session, plan, over.Number, at, null, ct);
        }
    }

    public override async Task<GetCookSessionResponse> GetCookSession(GetCookSessionRequest request, ServerCallContext context) =>
        new() { Session = await ReminderAsync(await store.ContractAsync(CookSessionStore.ParseId(request.Id), context.CancellationToken), context.GetHttpContext().User, context.CancellationToken) };

    public override async Task<ListCookSessionsResponse> ListCookSessions(ListCookSessionsRequest request, ServerCallContext context)
    {
        var response = new ListCookSessionsResponse();
        response.Sessions.AddRange(await store.ListActiveAsync(context.CancellationToken));
        return response;
    }

    public override async Task<JoinCookSessionResponse> JoinCookSession(JoinCookSessionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = CookSessionStore.ParseId(request.Id);
        var user = context.GetHttpContext().User;
        var me = await people.EnsureCallerAsync(user, ct);

        // Joining twice changes nothing, so it doesn't bump the version either.
        if (!await db.CookSessionCooks.AnyAsync(c => c.SessionId == id && c.PersonId == me.Id, ct))
        {
            long version;
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                version = await store.BumpAsync(id, ct);
                await store.JoinAsync(id, user, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }

            await notifier.ChangedAsync(id, version);
        }
        else if (!await db.CookSessions.AnyAsync(s => s.Id == id && s.State == CookSessionEntity.Active, ct))
        {
            throw RpcErrors.FailedPrecondition(CookSessionStore.FinishedMessage);
        }

        return new JoinCookSessionResponse { Session = await ReminderAsync(await store.ContractAsync(id, ct), context.GetHttpContext().User, ct) };
    }

    public override async Task<ClaimCookStepResponse> ClaimCookStep(ClaimCookStepRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, me, plan, ct) =>
            {
                var step = await StepAsync(id, StepNumber(plan, request.Number), ct);
                // The last claim holds: claiming someone else's step takes it over.
                step.ClaimedBy = me.Id;
            }),
        };

    public override async Task<ReleaseCookStepResponse> ReleaseCookStep(ReleaseCookStepRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, me, plan, ct) =>
            {
                var step = await StepAsync(id, StepNumber(plan, request.Number), ct);
                if (step.ClaimedBy is { } holder && holder != me.Id)
                {
                    var name = await db.People.Where(p => p.Id == holder).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? "Someone";
                    throw RpcErrors.FailedPrecondition($"{name} is on this step.");
                }

                step.ClaimedBy = null;
            }),
        };

    public override async Task<CompleteCookStepResponse> CompleteCookStep(CompleteCookStepRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, me, plan, ct) =>
            {
                var step = await StepAsync(id, StepNumber(plan, request.Number), ct);
                var now = clock.GetUtcNow();
                if (request.DoneTime?.ToDateTimeOffset() is { } was && was < now && was > now.AddDays(-LongWait.DaysAhead)) now = was;
                var planned = plan.Steps[request.Number - 1];
                var over = planned.Timing.Kind == Contracts.Recipes.V1.StepTimingKind.LongWait;
                if (over) await PartDoneAsync(id, plan, planned.Part, request.Reopen ? null : now, me, ct);
                if (request.Reopen)
                {
                    step.DoneBy = null;
                    step.DoneAt = null;
                    return;
                }

                step.DoneBy = me.Id;
                step.DoneAt = now;
                step.ClaimedBy = null;
            }),
        };

    /// <summary>What's left to wait is over with for now: the part's steps are done with it, nothing of it counts down, and its meal knows. Null: not after all.</summary>
    private async Task PartDoneAsync(Guid id, CookPlan plan, int part, DateTimeOffset? at, PersonEntity me, CancellationToken ct)
    {
        var session = await db.CookSessions.Include(s => s.Dishes).FirstAsync(s => s.Id == id, ct);
        if (await store.SetPartDoneAsync(session, plan, part, at, me.Id, ct) is { } meal) partsOver.Add(meal);
        if (at is null) return;
        foreach (var number in plan.Steps.Where(s => s.Part == part).Select(s => (short)s.Number))
        {
            var step = await StepAsync(id, number, ct);
            step.ClaimedBy = null;
            if (step.DoneAt is null) (step.DoneAt, step.DoneBy) = (at, me.Id);
            foreach (var timer in await db.CookSessionTimers.Where(t => t.SessionId == id && t.StepNumber == number).ToListAsync(ct)) CookTimers.Stop(timer);
        }
    }

    public override async Task<TickCookIngredientResponse> TickCookIngredient(TickCookIngredientRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, me, plan, ct) =>
            {
                if (request.Index < 0 || request.Index >= plan.Ingredients.Count)
                    throw RpcErrors.Invalid("index", $"There is no ingredient {request.Index}.");
                var index = (short)request.Index;
                var tick = await db.CookSessionTicks.FirstOrDefaultAsync(t => t.SessionId == id && t.IngredientIndex == index, ct);
                if (request.Ticked && tick is null)
                    db.CookSessionTicks.Add(new CookSessionTickEntity { SessionId = id, IngredientIndex = index, PersonId = me.Id, TickedAt = clock.GetUtcNow() });
                else if (!request.Ticked && tick is not null)
                    db.CookSessionTicks.Remove(tick);
            }),
        };

    public override async Task<StartCookTimerResponse> StartCookTimer(StartCookTimerRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, me, plan, ct) =>
            {
                var free = request.Label.Length > 0 || request.Minutes != 0;
                var given = (request.TimerId.Length > 0 ? 1 : 0) + (request.StepNumber != 0 ? 1 : 0) + (free ? 1 : 0);
                if (given != 1) throw RpcErrors.Invalid("timer_id", "Say which timer to start.");

                var now = clock.GetUtcNow();
                CookSessionTimerEntity timer;
                if (request.TimerId.Length > 0)
                {
                    timer = await TimerAsync(id, request.TimerId, ct);
                }
                else if (request.StepNumber != 0)
                {
                    var n = request.StepNumber;
                    if (n < 1 || n > plan.Steps.Count) throw RpcErrors.Invalid("step_number", $"There is no step {n}.");
                    var minutes = plan.Steps[n - 1].Minutes;
                    if (minutes <= 0) throw RpcErrors.Invalid("step_number", $"Step {n} has no timer.");
                    var number = (short)n;
                    timer = await db.CookSessionTimers.FirstOrDefaultAsync(t => t.SessionId == id && t.StepNumber == number, ct)
                        ?? Track(new CookSessionTimerEntity { Id = Guid.CreateVersion7(), SessionId = id, StepNumber = number, CreatedAt = now });
                    // A step's timer runs for the step's minutes as planned now (the recipe may have changed since).
                    if (CookTimers.StateAt(timer, now) is CookTimerState.Stopped or CookTimerState.Done)
                        timer.DurationSeconds = Math.Min(minutes, MaxTimerMinutes) * 60;
                }
                else
                {
                    var label = request.Label.Trim();
                    var errors = new Dictionary<string, string>();
                    if (label.Length is 0 or > MaxTimerLabel) errors["label"] = $"Name the timer (up to {MaxTimerLabel} characters).";
                    if (request.Minutes is < 1 or > MaxTimerMinutes) errors["minutes"] = $"Give the timer 1 to {MaxTimerMinutes} minutes.";
                    if (errors.Count > 0) throw RpcErrors.Invalid(errors);
                    timer = Track(new CookSessionTimerEntity
                    {
                        Id = Guid.CreateVersion7(), SessionId = id, Label = label, DurationSeconds = request.Minutes * 60, CreatedAt = now,
                    });
                }

                if (CookTimers.StateAt(timer, now) != CookTimerState.Running) timer.StartedBy = me.Id;
                CookTimers.Start(timer, now);
            }),
        };

    public override async Task<PauseCookTimerResponse> PauseCookTimer(PauseCookTimerRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, _, _, ct) =>
                CookTimers.Pause(await TimerAsync(id, request.TimerId, ct), clock.GetUtcNow())),
        };

    public override async Task<ResetCookTimerResponse> ResetCookTimer(ResetCookTimerRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, _, _, ct) =>
                db.CookSessionTimers.Remove(await TimerAsync(id, request.TimerId, ct))),
        };

    public override async Task<StopCookTimerResponse> StopCookTimer(StopCookTimerRequest request, ServerCallContext context) =>
        new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, _, _, ct) =>
                CookTimers.Stop(await TimerAsync(id, request.TimerId, ct))),
        };

    public override async Task<AddCookTimerTimeResponse> AddCookTimerTime(AddCookTimerTimeRequest request, ServerCallContext context)
    {
        var seconds = request.Seconds == 0 ? settings.Get(MiseSettings.TimerMore) * 60 : request.Seconds;
        if (seconds is < 1 or > MaxAdd) throw RpcErrors.Invalid("seconds", $"Add between 1 and {MaxAdd} seconds.");
        return new()
        {
            Session = await ChangeAsync(request.SessionId, context, async (id, _, _, ct) =>
            {
                if (!CookTimers.AddTime(await TimerAsync(id, request.TimerId, ct), seconds, clock.GetUtcNow())) throw RpcErrors.Invalid("seconds", "A timer can run for at most 24 hours.");
            }),
        };
    }

    public override async Task<FinishCookSessionResponse> FinishCookSession(FinishCookSessionRequest request, ServerCallContext context)
    {
        var note = request.Note.Trim();
        var errors = new Dictionary<string, string>();
        if (request.FreezePortions is < 0 or > MaxFreezePortions) errors["freeze_portions"] = $"Freeze between 0 and {MaxFreezePortions} portions.";
        if (note.Length > MaxNote) errors["note"] = $"Keep the note under {MaxNote} characters.";
        if (request.FreezePortions > 0)
            FreezerGrpcService.CheckContainers(request.FreezePortionsPerContainer, request.FreezePart, "freeze_portions_per_container", "freeze_part", errors);
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);

        // Any member may finish; marking the meal cooked and freezing need the freezer's permission, whatever the page showed.
        if ((request.MarkCooked || request.FreezePortions > 0) && !context.GetHttpContext().User.May(MisePolicies.Freezer))
            throw RpcErrors.PermissionDenied("Ask an adult to mark it cooked.");

        return new()
        {
            Session = await ChangeAsync(request.Id, context, async (id, me, plan, ct) =>
            {
                var session = await db.CookSessions.Include(s => s.Dishes).FirstAsync(s => s.Id == id, ct);
                var about = session.RecipeId;
                if (request.NoteRecipeId.Length > 0 && (!Guid.TryParse(request.NoteRecipeId, out about) || (about != session.RecipeId && !session.Dishes.Exists(d => d.RecipeId == about)))) throw RpcErrors.Invalid("note_recipe_id", "That wasn't cooked.");
                var entry = session.MealEntryId is { } entryId
                    ? await db.MealEntries.Include(m => m.Recipe).FirstOrDefaultAsync(m => m.Id == entryId, ct)
                    : null;
                var today = Weeks.Today(clock, zones);

                FreezerBatchEntity? batch = null;
                var marking = request.MarkCooked && entry is { Status: (short)MealEntryStatus.Planned };
                // A freezer meal makes no batch of its own: extra of the recipe that finished it is frozen as that recipe.
                var finishingFreezer = marking && entry is { Kind: (short)MealKind.Freezer, Cooked: false };
                if (marking)
                {
                    // However it was planned, it's cooked when it was: how long it keeps counts from then.
                    if (!entry!.Cooked && MealCooking.IsCooked(entry))
                    {
                        // Somebody may only say it's finished a day later.
                        var last = await db.CookSessionSteps.Where(s => s.SessionId == id && s.DoneAt != null).MaxAsync(s => s.DoneAt, ct);
                        await cooking.SetCookedOnAsync(entry, last is { } at ? Weeks.LocalDate(at, zones) : today, ct);
                    }

                    // The same code as CookMealEntry. A meal the plan already marked cooked is left alone: nothing more frozen.
                    batch = await cooking.MarkCookedAsync(entry, request.FreezePortions, today, ct, freezeLater: !request.LaterNotFrozen);
                    session.MarkedCooked = true;
                }

                if (request.FreezePortions > 0 && (!marking || finishingFreezer))
                {
                    var title = session.FrozenAs(await db.Recipes.Where(r => r.Id == session.RecipeId).Select(r => r.Title).FirstAsync(ct));
                    batch = await cooking.FreezeAsync(title, session.RecipeId, request.FreezePortions, today, ct);
                }

                if (batch is not null)
                {
                    // Only its later meals may have been frozen, which weren't known of above.
                    var packed = new Dictionary<string, string>();
                    FreezerGrpcService.CheckContainers(request.FreezePortionsPerContainer, request.FreezePart, "freeze_portions_per_container", "freeze_part", packed);
                    if (packed.Count > 0) throw RpcErrors.Invalid(packed);
                    batch.PortionsPerContainer = request.FreezePortionsPerContainer;
                    batch.Part = request.FreezePart.Trim();
                }

                session.FrozenBatchId = batch?.Id;
                session.State = CookSessionEntity.Finished;
                session.FinishedAt = clock.GetUtcNow();
                session.Note = note;
                if (note.Length > 0 && !await RecipeNoteGrpcService.AddIfRoomAsync(db, settings, about, id, me.Id, note, session.FinishedAt.Value, ct)) session.NoteWaitsFor = about;
                if (settings.Get(MiseSettings.AskNextTime)) await RecipeNoteGrpcService.OfferAsync(db, session, plan, session.FinishedAt.Value, ct);
                await Help.CookHelpStore.CookIsOverAsync(db, settings, [id], ct);
            }),
        };
    }

    /// <summary>
    /// One change to a session, in one transaction: bump the version (taking the row lock that serialises cooks and
    /// refusing a finished session), join the caller (Call 5), make the change against the plan as it stands, save
    /// and commit. A change that throws rolls all of it back, the bump included. Once committed, the session's
    /// watchers hear the new version on the hub (ADR-0004). Returns the session afterwards.
    /// </summary>
    private async Task<CookSession> ChangeAsync(string sessionId, ServerCallContext context,
        Func<Guid, PersonEntity, CookPlan, CancellationToken, Task> change)
    {
        var ct = context.CancellationToken;
        var id = CookSessionStore.ParseId(sessionId);
        var user = context.GetHttpContext().User;
        // A first sign-in opens its own transaction, so the caller's person is made before this one opens.
        await people.EnsureCallerAsync(user, ct);

        long version;
        // What people were told of and is dealt with now: a timer that was done and has been stopped or started again; everything, once the cooking's finished.
        List<string> over;
        bool finished, stepsChanged;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            version = await store.BumpAsync(id, ct);
            var me = await store.JoinAsync(id, user, ct);
            await change(id, me, await store.PlanAsync(id, ct), ct);
            over = [.. db.ChangeTracker.Entries<CookSessionTimerEntity>().Where(t => t.State is EntityState.Modified or EntityState.Deleted)
                .Select(t => (t.Entity.Id, End: t.OriginalValues.GetValue<DateTimeOffset?>(nameof(CookSessionTimerEntity.EndsAt))))
                .Where(t => t.End <= clock.GetUtcNow()).Select(t => CookNotices.Timer(t.Id, t.End!.Value))];
            finished = db.ChangeTracker.Entries<CookSessionEntity>().Any(s => s.Entity.Id == id && s.Entity.State == CookSessionEntity.Finished);
            stepsChanged = db.ChangeTracker.Entries<CookSessionStepEntity>().Any(s => s.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        await notifier.ChangedAsync(id, version);
        // Carried on, done or not done after all: what was said of its next part is over.
        if (finished || stepsChanged) await listeners.WithdrawAsync(CookNotices.Next(id));
        if (finished) await listeners.WithdrawAsync(CookNotices.About(id));
        else foreach (var timer in over) await listeners.WithdrawAsync(CookNotices.About(id), timer);

        foreach (var meal in partsOver) await listeners.WithdrawAsync(MealNotices.Part(meal));

        return await ReminderAsync(await store.ContractAsync(id, ct), user, ct);
    }

    /// <summary>Says on a resting cook whether the caller will hear of its next part: <see cref="NotificationScheduler"/> tells them, and on their phone.</summary>
    private async Task<CookSession> ReminderAsync(CookSession session, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct)
    {
        if (!session.Resting || CookOverDays.Next(session.Plan)?.Part is not { } next || next.StartTime.ToDateTimeOffset() <= clock.GetUtcNow()) return session;
        var early = next.WaitEndTime is not null;
        IReadOnlyCollection<Guid> named = NotificationScheduler.CooksOf(session);
        if (Guid.TryParse(session.MealEntryId, out var meal))
        {
            // A planned meal's reminders are the plan's: to its own cooks, and the last part's only with a time to eat at. A dish's last part is its meal's.
            if (await db.MealEntries.AsNoTracking().Include(m => m.Cooks).Include(m => m.With).ThenInclude(w => w!.Cooks).FirstOrDefaultAsync(m => m.Id == meal, ct) is not { Status: (short)MealEntryStatus.Planned, Cooked: false } entry
                || (early ? session.Plan.ReadyTime is not null : entry.ServeTime is null || entry.WithEntryId is not null)) return session;
            named = [.. MealParts.CooksOf(entry).Select(c => c.PersonId)];
        }

        // Unlisted, it's only those with the kind on and a phone to hear it by.
        var listening = await listeners.OfAsync((early ? NotificationKinds.EarlySteps : NotificationKinds.StartBy) with { ListedFor = TimeSpan.Zero }, ct);
        var me = PersonDirectory.SubjectOf(user);
        session.RemindsMe = NotificationRules.Recipients(named, listening.Keys).Any(p => listening[p].Subject == me);
        return session;
    }

    /// <summary>The step number if the plan has it, otherwise INVALID_ARGUMENT on <c>number</c>.</summary>
    private static short StepNumber(CookPlan plan, int number) =>
        number >= 1 && number <= plan.Steps.Count ? (short)number : throw RpcErrors.Invalid("number", $"There is no step {number}.");

    /// <summary>The step's stored state, tracked; a new row when nothing has happened to it yet.</summary>
    private async Task<CookSessionStepEntity> StepAsync(Guid id, short number, CancellationToken ct) =>
        db.CookSessionSteps.Local.FirstOrDefault(s => s.SessionId == id && s.Number == number)
        ?? await db.CookSessionSteps.FirstOrDefaultAsync(s => s.SessionId == id && s.Number == number, ct)
        ?? db.CookSessionSteps.Add(new CookSessionStepEntity { SessionId = id, Number = number }).Entity;

    /// <summary>The session's timer, tracked, or NOT_FOUND.</summary>
    private async Task<CookSessionTimerEntity> TimerAsync(Guid id, string timerId, CancellationToken ct)
    {
        if (!Guid.TryParse(timerId, out var t)) throw RpcErrors.NotFound("Timer");
        return await db.CookSessionTimers.FirstOrDefaultAsync(x => x.SessionId == id && x.Id == t, ct) ?? throw RpcErrors.NotFound("Timer");
    }

    private CookSessionTimerEntity Track(CookSessionTimerEntity timer) => db.CookSessionTimers.Add(timer).Entity;

    /// <summary>The cooks to add, the starter first then the chosen in order; null when one isn't a person here (or too many).</summary>
    private async Task<List<Guid>?> CooksAsync(IReadOnlyCollection<string> requested, Guid starter, CancellationToken ct)
    {
        if (requested.Count > MaxCooks) return null;
        var ids = new List<Guid> { starter };
        foreach (var text in requested)
        {
            if (!Guid.TryParse(text, out var id)) return null;
            if (!ids.Contains(id)) ids.Add(id);
        }

        var known = await db.People.Where(p => ids.Contains(p.Id)).CountAsync(ct);
        return known == ids.Count ? ids : null;
    }

    /// <summary>The name of whoever started the meal's active session, or null when it has none.</summary>
    private async Task<string?> StarterOfActiveAsync(Guid entryId, CancellationToken ct)
    {
        var active = await db.CookSessions.AsNoTracking()
            .Where(s => s.MealEntryId == entryId && s.State == CookSessionEntity.Active)
            .Select(s => new { s.StartedBy })
            .FirstOrDefaultAsync(ct);
        if (active is null) return null;
        var name = active.StartedBy is { } by ? await db.People.Where(p => p.Id == by).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        return name ?? "Someone";
    }
}
