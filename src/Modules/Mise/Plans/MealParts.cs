using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Cooking;
using Mise.Server.Data;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.Server.Plans;

/// <summary>One planned meal's (or dish's) recipe on its days.</summary>
/// <param name="Names">What each part comes to; the last is the meal itself.</param>
/// <param name="FirstSteps">Each part's first step, 0-based.</param>
/// <param name="Planned">Its times whatever the time is now, for what mustn't change by itself.</param>
public sealed record PartsOfMeal(MealEntryEntity Entry, Recipe Recipe, IReadOnlyList<string> Names, IReadOnlyList<LongWait> Waits, IReadOnlyList<int> FirstSteps, PartTimes Times, PartTimes Planned)
{
    /// <summary>How many of its parts are done on earlier days.</summary>
    public int Early => Waits.Count;

    /// <summary>The next early part to do (0-based); null when only the meal itself is left.</summary>
    public int? Next => Enumerable.Range(0, Early).LastOrDefault(i => Times.Parts[i].DoneAt is not null, -1) + 1 is var next && next < Early ? next : null;

    public bool Over(int part) => part < (Next ?? Early);

    /// <summary>The part an ingredient is first used in (0-based): one no step names is there from the start.</summary>
    public int PartUsing(int ingredient, IReadOnlyList<int>[] steps)
    {
        var step = System.Array.FindIndex(steps, s => s.Contains(ingredient));
        return step < 0 ? 0 : Enumerable.Range(0, FirstSteps.Count).Last(p => FirstSteps[p] <= step);
    }
}

/// <summary>
/// The parts planned meals have on earlier days (ADR-0011): their recipes' long waits, worked back from when each is served, with what's been moved and
/// done. Worked out on read, so moving, skipping or removing a meal takes them with it.
/// </summary>
public sealed class MealParts(MiseDbContext db, TimeProvider clock, IZones zones, ISettings settings, MealPreps preps)
{
    private const short Planned = (short)MealEntryStatus.Planned;
    private const short LongWaitKind = (short)StepTimingKind.LongWait;

    /// <summary>A roast nobody has weighed yet: near enough to say which day the parts before it are.</summary>
    private const int UnweighedGrams = 2000;

    /// <summary>When a meal with no time of its own is taken to be served. Dinner is the home's usual time to eat.</summary>
    public static TimeOnly ServedAt(MealEntryEntity entry, ISettings settings) => (entry.WithEntryId is null ? entry.ServeTime : entry.With?.ServeTime) ?? Usually((MealSlot)entry.Slot, settings.Get(MiseSettings.EatAt));

    public static TimeOnly Usually(MealSlot slot, TimeOnly eatAt) => slot switch
    {
        MealSlot.Breakfast => new TimeOnly(7, 30),
        MealSlot.Lunch => new TimeOnly(12, 30),
        MealSlot.Snacks => new TimeOnly(15, 0),
        MealSlot.Supper => new TimeOnly(20, 30),
        _ => eatAt,
    };

    /// <summary>Planned meals cooked from <paramref name="from"/> to <paramref name="to"/> with parts on earlier days, dishes too, in date order.</summary>
    public async Task<IReadOnlyList<PartsOfMeal>> BetweenAsync(DateOnly from, DateOnly to, CancellationToken ct, DateTimeOffset? now = null)
    {
        var meals = await Splitting(db.MealEntries.AsNoTracking().Where(m => m.Status == Planned && (m.CookAheadOn ?? m.Date) >= from && (m.CookAheadOn ?? m.Date) <= to))
            .Include(m => m.FreezerBatch).Include(m => m.Recipe).Include(m => m.Cooks).Include(m => m.With).ThenInclude(w => w!.Cooks)
            .OrderBy(m => m.Date).ThenBy(m => m.Slot).ThenBy(m => m.PlacedAt).ThenBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .AsSplitQuery().ToListAsync(ct);
        return [.. (await ForAsync(meals, ct, now)).Values];
    }

    private IQueryable<MealEntryEntity> Splitting(IQueryable<MealEntryEntity> meals) => meals.Where(m =>
        (m.Kind == (short)MealKind.Recipe && db.Recipes.Any(r => r.Id == m.RecipeId && r.Steps.Any(s => s.TimingKind == LongWaitKind)))
        || (m.Kind == (short)MealKind.Freezer && db.Recipes.Any(r => r.Id == m.FreezerBatch!.FinishRecipeId && r.Steps.Any(s => s.TimingKind == LongWaitKind))));

    /// <summary>The parts of those of <paramref name="entries"/> that are planned and have any. Their <c>Cooks</c>, <c>With</c> (and its cooks) and <c>FreezerBatch</c> should be loaded.</summary>
    public async Task<IReadOnlyDictionary<Guid, PartsOfMeal>> ForAsync(IReadOnlyCollection<MealEntryEntity> entries, CancellationToken ct, DateTimeOffset? at = null)
    {
        var planned = entries.Where(e => e.Status == Planned && MealCooking.RecipeToCook(e) is not null).ToList();
        if (planned.Count == 0) return new Dictionary<Guid, PartsOfMeal>();
        var wanted = planned.Select(e => MealCooking.RecipeToCook(e)!.Value).Distinct().ToList();
        var splitting = await db.Recipes.AsNoTracking().Where(r => wanted.Contains(r.Id) && r.Steps.Any(s => s.TimingKind == LongWaitKind)).Select(r => r.Id).ToListAsync(ct);
        planned.RemoveAll(e => !splitting.Contains(MealCooking.RecipeToCook(e)!.Value));
        if (planned.Count == 0) return new Dictionary<Guid, PartsOfMeal>();

        var recipes = new Dictionary<Guid, (Recipe Recipe, RoastProfile? Profile)>();
        foreach (var id in splitting) if (await CookPlanSource.LoadAsync(db, id, ct) is { } source) recipes[id] = source;
        var ids = planned.Select(e => e.Id).ToList();
        var known = (await db.MealEntryParts.AsNoTracking().Where(p => ids.Contains(p.EntryId)).ToListAsync(ct)).ToLookup(p => p.EntryId, p => new PartKnown(p.Number, p.DoneAt, p.StartAt));
        var alone = planned.Select(CooksOf).Where(c => c.Count == 1).Select(c => c[0].PersonId).Distinct().ToList();
        var subjects = alone.Count == 0 ? [] : await db.People.AsNoTracking().Where(p => alone.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Subject, ct);

        var now = at ?? clock.GetUtcNow();
        var heats = HeatingUp.Of(settings);
        // One cooked ahead is worked back from the day it's cooked, whole meal together.
        var ahead = await preps.ReadyAsync([.. planned.Where(e => e.CookAheadOn is not null).Select(e => e.WithEntryId ?? e.Id).Distinct()], ct);
        var result = new Dictionary<Guid, PartsOfMeal>();
        foreach (var entry in planned)
        {
            if (!recipes.TryGetValue(MealCooking.RecipeToCook(entry)!.Value, out var source)) continue;
            if (entry.CookAheadOn is not null) source.Recipe = CookedAhead.Of(source.Recipe);
            if (!LongWait.Splits(source.Recipe)) continue;
            var subject = CooksOf(entry) is [var one] ? subjects.GetValueOrDefault(one.PersonId) : null;
            var liked = RoastsLiked.By(settings, subject);
            var (grams, doneness) = CookPlanSource.RoastOr(0, Doneness.Unspecified, entry, source.Recipe, source.Profile, liked);
            if (grams == 0 && CookPlanner.NeedsWeight(source.Recipe)) grams = UnweighedGrams;
            var serve = entry.CookAheadOn is null ? ServeTimes.At(entry.Date, ServedAt(entry, settings), zones.Home).ToUniversalTime()
                : ahead.TryGetValue(entry.WithEntryId ?? entry.Id, out var ready) ? ready : preps.StartOf(entry);
            var days = Days(settings, zones.Home, subject) with { Known = [.. known[entry.Id]] };
            // Once it's had, or its time has gone by, there's nothing to be late for.
            var input = new CookPlanInput(source.Recipe, source.Profile, 0, grams, doneness, serve, null, now) { Heats = heats, Days = days with { AsPlanned = entry.Cooked || serve < now } };
            var parts = CookPlanner.Parts(input, serve)!.Value;
            var asPlanned = input.Days.AsPlanned ? parts.Times : CookPlanner.Parts(input with { Days = days with { AsPlanned = true } }, serve)!.Value.Times;
            result[entry.Id] = new PartsOfMeal(entry, source.Recipe, parts.Names, parts.Waits, parts.FirstSteps, parts.Times, asPlanned);
        }

        return result;
    }

    /// <summary>How long waits go on their days for a cook: their own usual time for early steps when there's one of them, else the home's.</summary>
    public static OverDays Days(ISettings settings, TimeZoneInfo zone, string? subject) => new()
    {
        Zone = zone, EatAt = settings.Get(MiseSettings.EatAt), EarlyAt = settings.Get(MiseSettings.EarlyStepsAt, subject is { Length: > 0 } ? Whom.Person(subject) : Whom.Home),
    };

    // A dish is cooked by its meal's cooks.
    public static IReadOnlyList<MealEntryCookEntity> CooksOf(MealEntryEntity e) => e.WithEntryId is null ? e.Cooks : e.With?.Cooks ?? [];

    public DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zones.Home).DateTime);

    /// <summary>The early parts as the plan has them. A meal that's been had keeps only those that were done.</summary>
    public IEnumerable<MealPart> Contract(PartsOfMeal meal)
    {
        var today = DayOf(clock.GetUtcNow());
        var title = meal.Entry.Kind == (short)MealKind.Freezer ? meal.Recipe.Title : meal.Entry.PizzaMm is not null ? PizzaRules.TitleOf(meal.Entry) : meal.Entry.Recipe?.Title ?? meal.Recipe.Title;
        for (var i = 0; i < meal.Early; i++)
        {
            var time = meal.Times.Parts[i];
            if (meal.Entry.Cooked && time.DoneAt is null) continue;
            yield return new MealPart
            {
                EntryId = meal.Entry.Id.ToString(), Number = i + 1, Name = meal.Names[i], Title = WaitText.PartTitle(meal.Names[i], i + 1, title, meal.Entry.Date, today),
                Date = Weeks.ToText(DayOf(time.Start)), StartTime = Timestamp.FromDateTimeOffset(time.Start), Minutes = (int)Math.Round((time.End - time.Start).TotalMinutes),
                EarliestTime = Timestamp.FromDateTimeOffset(time.Earliest), LatestTime = Timestamp.FromDateTimeOffset(time.Latest), Moved = time.Moved,
                DoneTime = time.DoneAt is { } done ? Timestamp.FromDateTimeOffset(done) : null,
                WaitMinutes = (int)Math.Round((meal.Times.Parts[i + 1].Start - time.End).TotalMinutes), WaitPlace = meal.Recipe.Method.Where(s => s.Timing?.Kind == StepTimingKind.LongWait).ElementAt(i).Timing.WaitPlace,
                Late = meal.Times.ReadyAt is not null && meal.Next == i,
                MealDate = Weeks.ToText(meal.Entry.Date), MealSlot = (MealSlot)meal.Entry.Slot, MealTitle = title, RecipeId = meal.Recipe.Id, Equipment = meal.Recipe.ShownEquipment,
            };
        }
    }

    /// <summary>The soonest day it could be ready, when that's after its own; else empty.</summary>
    public string ReadyFrom(PartsOfMeal meal) => meal.Entry.Cooked || meal.Times.ReadyAt is not { } ready ? "" : Weeks.ToText(DayOf(ready));

    /// <summary>
    /// The day each of the recipe's lines is needed (by its place in the recipe), for those an early part uses: the day the plan had for that part, so a list doesn't change by itself,
    /// but never before the meal was planned.
    /// </summary>
    public IReadOnlyDictionary<int, DateOnly> NeededOn(PartsOfMeal meal)
    {
        var steps = StepIngredients.Assign(meal.Recipe.Ingredients, [.. meal.Recipe.Method.Select(s => Recipes.StepText.Plain(s.Text))]);
        var placed = DayOf(meal.Entry.PlacedAt);
        var needed = new Dictionary<int, DateOnly>();
        for (var i = 0; i < meal.Recipe.Ingredients.Count; i++)
        {
            var part = meal.PartUsing(i, steps);
            if (part >= meal.Early) continue;
            var day = DayOf(meal.Planned.Parts[part].Start);
            if (day < placed) day = placed;
            if (day < meal.Entry.CookedOn) needed[i] = day;
        }

        return needed;
    }

    /// <summary>The recipe's lines (by place) whose early part has been done: what they name is used, so it's not bought.</summary>
    public static IReadOnlySet<int> Used(PartsOfMeal meal)
    {
        var steps = StepIngredients.Assign(meal.Recipe.Ingredients, [.. meal.Recipe.Method.Select(s => Recipes.StepText.Plain(s.Text))]);
        return Enumerable.Range(0, meal.Recipe.Ingredients.Count).Where(i => meal.PartUsing(i, steps) is var part && part < meal.Early && meal.Over(part)).ToHashSet();
    }

    /// <summary>Says a part, and those before it, is done, and when; or that it isn't after all, nor those after it. Tracked, not saved.</summary>
    public async Task SetDoneAsync(PartsOfMeal meal, int number, DateTimeOffset? doneAt, Guid? by, CancellationToken ct)
    {
        var rows = await db.MealEntryParts.Where(p => p.EntryId == meal.Entry.Id).ToDictionaryAsync(p => (int)p.Number, ct);
        for (var n = 1; n <= meal.Early; n++)
        {
            if (!rows.TryGetValue(n, out var row))
            {
                if (doneAt is null || n > number) continue;
                db.MealEntryParts.Add(row = new MealEntryPartEntity { EntryId = meal.Entry.Id, Number = (short)n });
            }

            if (n < number && doneAt is { } at && row.DoneAt is null)
            {
                // Nobody said when: as planned, unless that's still to come.
                var would = meal.Times.Parts[n - 1].End.ToUniversalTime();
                (row.DoneAt, row.DoneBy) = (would < at ? would : at, by);
            }
            else if (n == number) (row.DoneAt, row.DoneBy) = (doneAt?.ToUniversalTime(), doneAt is null ? null : by);
            else if (n > number && doneAt is null) (row.DoneAt, row.DoneBy) = (null, null);
        }
    }
}
