using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Plans;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.Server.Notifications;

/// <summary>
/// Works out which timed notifications are due at a moment and sends them (each once, through the log in
/// <see cref="INotifier"/>): start-by for today's and tomorrow's planned meals with a serve time, worked back
/// with the same planner the Cook tab uses; the parts of a meal done days before it, the same way; thaw reminders for planned freezer meals, by each person's lead; and, for
/// active cook sessions and kitchen timers, timers that are done and heat changes that are due.
/// </summary>
public sealed class NotificationScheduler(MiseDbContext db, Listeners listeners, ReminderTrial trial, MealServings servings, CookSessionStore sessions,
    MealParts parts, MealPreps preps, IZones zones, ISettings settings, MealCooking cooking, ILogger<NotificationScheduler> log)
{
    private const short Planned = (short)MealEntryStatus.Planned;

    /// <summary>Sends whatever is due at <paramref name="now"/>. Returns how many notifications were sent.</summary>
    public Task<int> RunOnceAsync(DateTimeOffset now, CancellationToken ct) =>
        // PostgreSQL keeps instants in UTC, and Npgsql takes only UTC offsets.
        RunAsync(new Moments(now.ToUniversalTime()), new TellsPeople(listeners, trial), ct);

    /// <summary>The same, and <paramref name="moments"/> says when there's next one.</summary>
    /// <param name="moments">When it is, and what's to come.</param>
    /// <param name="tells">Who says what's due.</param>
    /// <param name="ct">Stops it.</param>
    internal async Task<int> RunAsync(Moments moments, ITells tells, CancellationToken ct)
    {
        var now = moments.Now;
        var zone = zones.Home;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var sent = 0;
        sent += await StartByAsync(moments, tells, today, zone, ct);
        sent += await EarlyStepsAsync(moments, tells, today, zone, ct);
        sent += await RestingAsync(moments, tells, today, zone, ct);
        sent += await ThawAsync(moments, tells, today, zone, ct);
        sent += await CookingAsync(moments, tells, zone, ct);
        await LaterDaysAsync(moments, today, zone, ct);
        return sent;
    }

    /// <summary>Meals past the days looked at above are looked at once those have come nearer: from midnight.</summary>
    private async Task LaterDaysAsync(Moments moments, DateOnly today, TimeZoneInfo zone, CancellationToken ct)
    {
        var tomorrow = today.AddDays(1);
        var days = await db.MealEntries.AsNoTracking().Where(m => m.Status == Planned && !m.Cooked && (m.CookAheadOn ?? m.Date) > tomorrow).Select(m => m.CookAheadOn ?? m.Date).Distinct().ToListAsync(ct);
        foreach (var day in days)
            foreach (var ahead in (int[])[1, NotificationLead.MaxDays, LongWait.DaysAhead])
                if (day.AddDays(-ahead) is var from && from > today) moments.LookAgainAt(ServeTimes.At(from, TimeOnly.MinValue, zone));
    }

    private async Task<int> StartByAsync(Moments moments, ITells tells, DateOnly today, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = moments.Now;
        var listening = await listeners.OfAsync(NotificationKinds.StartBy, ct);
        if (listening.Count == 0) return 0;
        var kind = NotificationKinds.StartBy with { GoodFor = settings.Get(MiseSettings.StartByWorth) };
        var grace = NotificationRules.Grace(kind);
        var meals = await (await ToCookAsync(ct)).Include(m => m.Eaters).Include(m => m.Cooks).Include(m => m.FreezerBatch)
            // One cooked ahead is told of on the day it's cooked, and not again on the day it's eaten.
            .Where(m => (m.CookAheadOn ?? m.Date) >= today && (m.CookAheadOn ?? m.Date) <= today.AddDays(1) && m.WithEntryId == null
                // A freezer meal is started by the recipe that finishes it; with none there's nothing to start.
                && ((m.Kind == (short)MealKind.Recipe && m.RecipeId != null) || (m.Kind == (short)MealKind.Freezer && m.FreezerBatch!.FinishRecipeId != null)
                    // One that's only a name, by what's made for it.
                    || (m.Kind == (short)MealKind.Note && db.MealEntries.Any(d => d.WithEntryId == m.Id && d.Kind == (short)MealKind.Recipe && d.RecipeId != null && !d.Cooked)))
                && (m.ServeTime != null || m.CookAheadOn != null))
            .AsSplitQuery()
            .ToListAsync(ct);
        // When cooking each has to be done: when it's served, or when it's ready on the day it's cooked ahead.
        var ready = await preps.ReadyAsync([.. meals.Where(m => m.CookAheadOn is not null).Select(m => m.Id)], ct);
        meals.RemoveAll(m => m.CookAheadOn is not null && !ready.ContainsKey(m.Id));
        DateTimeOffset Done(MealEntryEntity m) => m.CookAheadOn is null ? ServeTimes.At(m.Date, m.ServeTime!.Value, zone) : ready[m.Id];
        // Long since on the table: whatever it took, it was to be started before then. Said first, as working one out is most of this round's work.
        meals.RemoveAll(m => Done(m) + grace < now);
        if (meals.Count == 0) return 0;
        var eating = await servings.ResolveAsync(meals, ct);
        var sent = 0;
        foreach (var meal in meals)
        {
            var serve = Done(meal);
            var mealServings = meal.Kind == (short)MealKind.Freezer ? MealServings.FinishServings(meal, eating[meal.Id]) : MealServings.ServingsOf(meal, eating[meal.Id]);
            if (await StartAsync(meal, mealServings, serve, zone, now, ct) is not { } first) continue;
            var before = sent;
            var what = first.Title == "Start" ? first.Sub : first.Title;
            foreach (var person in NotificationRules.Recipients([.. meal.Cooks.Select(c => c.PersonId)], listening.Keys))
            {
                var ahead = settings.Get(MiseSettings.StartByAhead, Whom.Person(listening[person].Subject));
                // Times as they have them.
                using var words = Wording.For(settings, Whom.Person(listening[person].Subject));
                var eat = meal.CookAheadOn is null ? $"Eat at {NotificationRules.Clock(serve, zone)}." : $"For {NotificationRules.When(meal.Date, (MealSlot)meal.Slot, today)}, ready about {NotificationRules.Clock(serve, zone)}.";
                foreach (var (due, headsUp) in NotificationRules.StartByTimes(first.Start, ahead))
                {
                    if (!moments.IsDue(due, grace) || !NotificationRules.IsStartByDue(due, headsUp, first.Start, now, grace)) continue;
                    var payload = headsUp
                        ? new Notice($"Start {meal.Title} in {NotificationRules.MinutesTo(first.Start, now)}", $"Start by {NotificationRules.Clock(first.Start, zone)}{(what.Length > 0 ? $": {NotificationRules.Sentence(what)}" : ".")} {eat}", "/mise/cook", $"start-{meal.Id}", MealNotices.Start(meal.Id), $"{due.UtcDateTime:O}")
                        : new Notice($"Time to start {meal.Title}", $"{(what.Length > 0 ? NotificationRules.Sentence(what) + " " : "")}{eat}", "/mise/cook", $"start-{meal.Id}", MealNotices.Start(meal.Id), $"{due.UtcDateTime:O}");
                    // It stays listed until it's time.
                    var said = headsUp ? kind with { ListedFor = first.Start - now } : kind;
                    if (await tells.SendOnceAsync(listening[person], said, meal.Id.ToString(), NotificationRules.ByTheClock(headsUp ? NotificationRules.NearlyKnownBy(first.Start) : due, zone), payload, ct)) sent++;
                }
            }

            // Taken off, moved, or started while it was being said: whoever did that had nothing to withdraw yet.
            if (sent > before && !await (await ToCookAsync(ct)).AnyAsync(m => m.Id == meal.Id && m.Date == meal.Date && m.ServeTime == meal.ServeTime && m.CookAheadOn == meal.CookAheadOn && m.CookAheadAt == meal.CookAheadAt, ct)) await tells.WithdrawAsync(MealNotices.Start(meal.Id));
        }

        return sent;
    }

    /// <summary>The parts of meals that are done days before them: each is told once for the time it's at, and again only when that changes.</summary>
    private async Task<int> EarlyStepsAsync(Moments moments, ITells tells, DateOnly today, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = moments.Now;
        var listening = await listeners.OfAsync(NotificationKinds.EarlySteps, ct);
        if (listening.Count == 0) return 0;
        var kind = NotificationKinds.EarlySteps with { GoodFor = settings.Get(MiseSettings.EarlyStepsWorth) };
        var meals = await parts.BetweenAsync(today, today.AddDays(LongWait.DaysAhead), ct, now);
        if (meals.Count == 0) return 0;
        var toCook = (await (await ToCookAsync(ct)).Where(m => m.Date >= today).Select(m => m.Id).ToListAsync(ct)).ToHashSet();
        var sent = 0;
        foreach (var meal in meals.Where(m => toCook.Contains(m.Entry.Id)))
        {
            // Too late for it is for the plan to say; the ones after the next wait for it.
            if (meal.Next is not { } next || meal.Times.ReadyAt is not null) continue;
            var time = meal.Times.Parts[next];
            var before = sent;
            foreach (var person in NotificationRules.Recipients([.. MealParts.CooksOf(meal.Entry).Select(c => c.PersonId)], listening.Keys))
            {
                var due = time.Start.AddMinutes(-settings.Get(MiseSettings.EarlyStepsAhead, Whom.Person(listening[person].Subject)));
                if (!moments.IsDue(due, NotificationRules.Grace(kind) + (time.Start - due))) continue;
                using var words = Wording.For(settings, Whom.Person(listening[person].Subject));
                var date = parts.DayOf(time.Start);
                var long_ = meal.Recipe.Method.Where(s => s.Timing?.Kind == Contracts.Recipes.V1.StepTimingKind.LongWait).ElementAt(next).Timing;
                var minutes = (int)Math.Round((time.End - time.Start).TotalMinutes);
                var payload = new Notice(WaitText.PartTitle(meal.Names[next], next + 1, PizzaRules.TitleOf(meal.Entry), meal.Entry.Date, today),
                    $"At {NotificationRules.Clock(time.Start, zone)}{(minutes > 0 ? $", about {Time.Format(minutes)}" : "")}. Then {WaitText.Length(long_)}.",
                    $"/mise/plan/{Weeks.ToText(date)}/day/{Weeks.ToText(date)}", $"part-{meal.Entry.Id}", MealNotices.Part(meal.Entry.Id), $"{next + 1}@{time.Start.UtcDateTime:O}");
                if (await tells.SendOnceAsync(listening[person], kind, $"{meal.Entry.Id}:{next + 1}", NotificationRules.ByTheClock(time.Start, zone), payload, ct)) sent++;
            }

            // Done, moved or taken off while it was being said: whoever did that had nothing to withdraw yet.
            if (sent == before) continue;
            var still = await (await ToCookAsync(ct)).Include(m => m.Cooks).Include(m => m.With).ThenInclude(w => w!.Cooks).Include(m => m.FreezerBatch).AsSplitQuery().Where(m => m.Id == meal.Entry.Id).ToListAsync(ct);
            if ((await parts.ForAsync(still, ct, now)).GetValueOrDefault(meal.Entry.Id) is not { } same || same.Next != next || same.Times.Parts[next].Start != time.Start) await tells.WithdrawAsync(MealNotices.Part(meal.Entry.Id));
        }

        return sent;
    }

    /// <summary>
    /// Cooks over days that aren't on the plan, resting before their next part: an early part is told of as a planned meal's is, the last as when to start cooking.
    /// Once for each time the wait before it began, however the part's own time moves, to whoever cooked it.
    /// </summary>
    private async Task<int> RestingAsync(Moments moments, ITells tells, DateOnly today, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = moments.Now;
        var sent = 0;
        var resting = await sessions.RestingAloneAsync(now, ct);
        if (resting.Count == 0) return 0;
        var kinds = new Dictionary<bool, (NotificationKind Kind, IReadOnlyDictionary<Guid, Listener> Listening)>
        {
            [true] = (NotificationKinds.EarlySteps with { GoodFor = settings.Get(MiseSettings.EarlyStepsWorth) }, await listeners.OfAsync(NotificationKinds.EarlySteps, ct)),
            [false] = (NotificationKinds.StartBy with { GoodFor = settings.Get(MiseSettings.StartByWorth) }, await listeners.OfAsync(NotificationKinds.StartBy, ct)),
        };
        foreach (var session in resting)
        {
            if (CookOverDays.Next(session.Plan) is not var (part, since)) continue;
            var id = Guid.Parse(session.Id);
            var early = part.WaitEndTime is not null;
            var (kind, listening) = kinds[early];
            var (start, end) = (part.StartTime.ToDateTimeOffset(), part.EndTime.ToDateTimeOffset());
            var serve = session.Plan.ServeTime.ToDateTimeOffset();
            var steps = session.Plan.Steps.Where(s => s.Part == part.Number).ToList();
            var first = NotificationRules.Sentence(steps[0].Text);
            var before = sent;
            foreach (var person in NotificationRules.Recipients(CooksOf(session), listening.Keys))
            {
                var whom = Whom.Person(listening[person].Subject);
                var due = start.AddMinutes(-settings.Get(early ? MiseSettings.EarlyStepsAhead : MiseSettings.StartByAhead, whom));
                if (!moments.IsDue(due, NotificationRules.Grace(kind) + (start - due))) continue;
                using var words = Wording.For(settings, whom);
                var minutes = (int)Math.Round((end - start).TotalMinutes);
                var (title, body) = early
                    ? (WaitText.PartTitle(part.Name, part.Number, part.Dish.Length > 0 ? part.Dish : session.Title, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(serve, zone).DateTime), today),
                        $"{first} At {NotificationRules.Clock(start, zone)}{(minutes > 0 ? $", about {Time.Format(minutes)}" : "")}. Then {WaitText.Length(steps[^1].Timing)}.")
                    : now < start ? ($"Start {session.Title} in {NotificationRules.MinutesTo(start, now)}", $"{first} Start by {NotificationRules.Clock(start, zone)}. Eat at {NotificationRules.Clock(serve, zone)}.")
                    : ($"Time to start {session.Title}", $"{first} Eat at {NotificationRules.Clock(serve, zone)}.");
                var said = early || now >= start ? kind : kind with { ListedFor = start - now + NotificationRules.Grace(kind) };
                if (await tells.SendOnceAsync(listening[person], said, $"{id}:{part.Number}", since, new Notice(title, body, $"/mise/cook/sessions/{id}", $"next-{id}", CookNotices.Next(id), $"{part.Number}@{since.UtcDateTime:O}"), ct)) sent++;
            }

            // Carried on with, undone or finished while it was being said: whoever did that had nothing to withdraw yet.
            if (sent > before && ((await sessions.RestingAloneAsync(now, ct, id)).SingleOrDefault() is not { } still || CookOverDays.Next(still.Plan) is not var (same, then) || same.Number != part.Number || then != since))
                await tells.WithdrawAsync(CookNotices.Next(id));
        }

        return sent;
    }

    /// <summary>Everyone who cooks it: whoever started it, and whoever joined by doing or taking a step.</summary>
    public static IReadOnlyCollection<Guid> CooksOf(CookSession session) =>
        [.. session.Cooks.Select(c => c.PersonId).Append(session.StartedByPersonId).Where(p => p.Length > 0).Select(Guid.Parse).Distinct()];

    /// <summary>Planned, and neither cooked nor being cooked: cook mode says what's next. A dish is cooked with its meal. One resting between its parts isn't being cooked.</summary>
    private async Task<IQueryable<MealEntryEntity>> ToCookAsync(CancellationToken ct)
    {
        var cooking = (await sessions.BeingCookedAsync(ct)).ToList();
        return db.MealEntries.AsNoTracking().Where(m => m.Status == Planned && !m.Cooked && !cooking.Contains(m.Id) && (m.WithEntryId == null || !cooking.Contains(m.WithEntryId.Value)));
    }

    /// <summary>The first thing to do for a meal served at <paramref name="serve"/>, as the Cook tab works it out; null when it can't (a roast with no weight kept).</summary>
    private async Task<TimelineRow?> StartAsync(MealEntryEntity meal, int mealServings, DateTimeOffset serve, TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        if (await CookPlanSource.OwnAsync(db, cooking, meal, ct) is not { } own || (meal.Kind == (short)MealKind.Note ? own.RecipeId : MealCooking.RecipeToCook(meal)) is not { } toCook
            || await CookPlanSource.LoadAsync(db, toCook, ct) is not var (recipe, profile)) return null;
        var ahead = meal.CookAheadOn is not null;
        if (ahead) recipe = CookedAhead.Of(recipe);
        // A roast is worked back from the weight kept on the meal; without one it waits for the start sheet.
        var grams = 0;
        var liked = await RoastsLiked.ForAsync(db, settings, meal.Id, null, ct);
        var doneness = profile is null ? Doneness.Unspecified : RoastCalculator.DonenessOr(profile, liked);
        if (CookPlanner.NeedsWeight(recipe))
        {
            if (MealRoasts.Stored(own.WeightGrams, own.Doneness, profile, liked) is not { } roast) return null;
            (grams, doneness) = (roast.Grams, roast.Doneness);
        }

        var cookedFor = own == meal ? Math.Min(100, mealServings + meal.ExtraToFreeze + (await servings.LaterAsync([meal.Id], ct))[meal.Id].Sum(m => m.Servings))
            : await CookPlanSource.DishServingsAsync(servings, own, mealServings, ct);
        var input = new CookPlanInput(recipe, profile, cookedFor, grams, doneness, serve, null, now, IngredientPicking.Load(own.Picks)) { Heats = HeatingUp.Of(settings) };
        if (CookPlanner.Validate(input).Count > 0) return null;
        try
        {
            var (dishes, _) = await CookPlanSource.DishesAsync(db, servings, meal.Id, liked, ct, null, own == meal ? null : own.Id);
            var each = mealServings > 0 ? mealServings : recipe.Servings;
            input = input with { Days = MealParts.Days(settings, zone, null) };
            List<CookPlanInput> others = [.. dishes.Select(d => CookPlanSource.Input(input, ahead ? d with { Recipe = CookedAhead.Of(d.Recipe) } : d, each))];
            var plan = CookPlanner.Together(input, others);
            // Over days, only its last part is for today: the ones before it were told of on their own days.
            if (plan.Parts.Count > 0) plan = CookOverDays.Plan(input, others, plan.Steps.Max(s => s.Part), null)?.Plan ?? plan;
            return CookPlanText.NextStart(plan, profile, zone);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            log.LogWarning(e, "Couldn't work out when to start meal {Meal}", meal.Id);
            return null;
        }
    }

    private async Task<int> ThawAsync(Moments moments, ITells tells, DateOnly today, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = moments.Now;
        var listening = await listeners.OfAsync(NotificationKinds.Thaw, ct);
        if (listening.Count == 0) return 0;
        var kind = NotificationKinds.Thaw with { GoodFor = settings.Get(MiseSettings.ThawWorth) };
        var meals = await (await ToCookAsync(ct)).Include(m => m.Cooks).Include(m => m.With).ThenInclude(w => w!.Cooks)
            // It's wanted thawed by the day it's cooked.
            .Where(m => (m.CookAheadOn ?? m.Date) >= today && (m.CookAheadOn ?? m.Date) <= today.AddDays(NotificationLead.MaxDays) && m.Kind == (short)MealKind.Freezer)
            .AsSplitQuery()
            .ToListAsync(ct);
        if (meals.Count == 0) return 0;
        var sent = 0;
        foreach (var meal in meals)
        {
            // A dish is cooked by its meal's cooks.
            var cooks = (meal.With?.Cooks ?? meal.Cooks).Select(c => c.PersonId).ToList();
            var before = sent;
            var mealStart = ServeTimes.At(meal.CookedOn, TimeOnly.MinValue, zone);
            foreach (var person in NotificationRules.Recipients(cooks, listening.Keys))
            {
                var due = NotificationRules.ThawAt(meal.CookedOn, listening[person].Lead ?? NotificationKinds.Thaw.Lead!, zone);
                // Past the meal's own day it's too late to thaw it.
                if (!moments.IsDue(due, NotificationRules.Grace(kind)) || now >= mealStart.AddDays(1)) continue;
                var payload = new Notice($"Move the {NotificationRules.InSentence(meal.Title)} to the fridge",
                    $"{(meal.CookAheadOn is { } cookOn ? $"It's cooked {NotificationRules.DayWord(cookOn, today)}" : $"It's for {NotificationRules.When(meal.Date, (MealSlot)meal.Slot, today)}")}, so it has time to thaw.",
                    $"/mise/plan/{Weeks.ToText(meal.Date)}/day/{Weeks.ToText(meal.Date)}", $"thaw-{meal.Id}", MealNotices.Thaw(meal.Id), Weeks.ToText(meal.Date));
                if (await tells.SendOnceAsync(listening[person], kind, meal.Id.ToString(), NotificationRules.ByTheClock(due, zone), payload, ct)) sent++;
            }

            if (sent > before && !await (await ToCookAsync(ct)).AnyAsync(m => m.Id == meal.Id && m.Date == meal.Date && m.CookAheadOn == meal.CookAheadOn, ct)) await tells.WithdrawAsync(MealNotices.Thaw(meal.Id));
        }

        return sent;
    }

    private async Task<int> CookingAsync(Moments moments, ITells tells, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = moments.Now;
        var listening = await listeners.OfAsync(NotificationKinds.CookTimers, ct);
        if (listening.Count == 0) return 0;
        var kind = NotificationKinds.CookTimers with { GoodFor = settings.Get(MiseSettings.TimersWorth) };
        var grace = NotificationRules.Grace(kind);
        var since = now - grace;
        var sent = 0;

        var active = await db.CookSessions.AsNoTracking().Include(s => s.Cooks).Include(s => s.Timers)
            .Where(s => s.State == CookSessionEntity.Active)
            .AsSplitQuery()
            .ToListAsync(ct);
        var cooksOf = active.ToDictionary(s => s.Id, s => (IReadOnlyCollection<Guid>)[.. s.Cooks.Select(c => c.PersonId)]);
        foreach (var session in active)
        {
            CookPlan plan;
            try
            {
                plan = await sessions.PlanAsync(session.Id, ct);
            }
            catch (Grpc.Core.RpcException)
            {
                continue; // gone meanwhile
            }

            var told = sent;
            var url = $"/mise/cook/sessions/{session.Id}";
            var recipients = NotificationRules.Recipients(cooksOf[session.Id], listening.Keys);
            foreach (var timer in session.Timers.Where(t => t.State == CookSessionTimerEntity.Running && t.EndsAt is { } end && end > since && moments.IsDue(end)))
            {
                var label = timer.Label.Length > 0 ? timer.Label
                    : timer.StepNumber is { } n && n >= 1 && n <= plan.Steps.Count ? $"Step {n}" : "A timer";
                var step = timer.StepNumber is { } s && s >= 1 && s <= plan.Steps.Count ? plan.Steps[s - 1].Text : "";
                var payload = new Notice($"{label} is done", step.Length > 0 ? step : RecipeTitle(plan), url, $"timer-{timer.Id}", CookNotices.About(session.Id), CookNotices.Timer(timer.Id, timer.EndsAt!.Value));
                var before = sent;
                foreach (var person in recipients)
                {
                    if (await tells.SendOnceAsync(listening[person], kind, $"timer:{timer.Id}", timer.EndsAt!.Value, payload, ct)) sent++;
                }

                // Stopped while it was being said: whoever stopped it had nothing to withdraw yet.
                if (sent > before && !await db.CookSessionTimers.AnyAsync(t => t.Id == timer.Id && t.State == CookSessionTimerEntity.Running && t.EndsAt == timer.EndsAt, ct)) await tells.WithdrawAsync(payload.About!, payload.Occasion);
            }

            var source = await CookPlanSource.LoadAsync(db, session.RecipeId, ct);
            foreach (var alert in NotificationRules.CookAlerts(plan, source?.Profile).Where(a => moments.IsDue(a.At, grace)))
            {
                foreach (var person in recipients)
                {
                    using var words = Wording.For(settings, Whom.Person(listening[person].Subject));
                    var payload = new Notice(alert.Title, alert.Body.Length > 0 ? $"{alert.Body}: now ({NotificationRules.Clock(alert.At, zone)})." : $"Now ({NotificationRules.Clock(alert.At, zone)}).",
                        url, alert.Tag(session.Id), CookNotices.About(session.Id), CookNotices.At(alert.Key, alert.At));
                    if (await tells.SendOnceAsync(listening[person], kind, $"{session.Id}:{alert.Key}", alert.At, payload, ct)) sent++;
                }
            }

            // The cooking finished while its timers and heat were being said.
            if (sent > told && !await db.CookSessions.AnyAsync(s => s.Id == session.Id && s.State == CookSessionEntity.Active, ct)) await tells.WithdrawAsync(CookNotices.About(session.Id));
        }

        var kitchen = await db.KitchenTimers.AsNoTracking()
            .Where(t => t.State == KitchenTimerEntity.Running && t.EndsAt != null && t.EndsAt > since)
            .ToListAsync(ct);
        foreach (var timer in kitchen.Where(t => moments.IsDue(t.EndsAt!.Value)))
        {
            // A session's timer goes to its cooks; one from the Cook tab to whoever set it, or everyone when that's not known.
            IReadOnlyCollection<Guid> named = timer.CookSessionId is { } sid && cooksOf.TryGetValue(sid, out var c) ? c
                : timer.CreatedBy is { } by ? [by] : [];
            var url = timer.CookSessionId is { } session ? $"/mise/cook/sessions/{session}" : "/mise/cook";
            var payload = new Notice($"{(timer.Label.Length > 0 ? timer.Label : "Your timer")} is done", "Kitchen timer.", url, $"timer-{timer.Id}", KitchenTimers.About(timer.Id), KitchenTimers.Occasion(timer.EndsAt!.Value));
            var before = sent;
            foreach (var person in NotificationRules.Recipients(named, listening.Keys))
            {
                if (await tells.SendOnceAsync(listening[person], kind, $"kitchen:{timer.Id}", timer.EndsAt!.Value, payload, ct)) sent++;
            }

            // Dismissed, or given more time, while it was being said.
            if (sent > before && !await db.KitchenTimers.AnyAsync(t => t.Id == timer.Id && t.State == KitchenTimerEntity.Running && t.EndsAt == timer.EndsAt, ct)) await tells.WithdrawAsync(payload.About!, payload.Occasion);
        }

        return sent;
    }

    private static string RecipeTitle(CookPlan plan) => plan.Steps.FirstOrDefault()?.Dish is { Length: > 0 } dish ? dish : "Cook mode";
}
