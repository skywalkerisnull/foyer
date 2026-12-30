using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Data;
using Mise.Server.Plans;

namespace Mise.Server.Cooking;

/// <summary>Cooking what goes over days (ADR-0011): which part to start at, and what a planned meal knows of its parts.</summary>
public static class CookOverDays
{
    /// <summary>A meal's own moved and done parts, by the meal or dish they're of.</summary>
    public static async Task<ILookup<Guid, PartKnown>> KnownAsync(MiseDbContext db, IReadOnlyCollection<Guid> entries, CancellationToken ct) =>
        (entries.Count == 0 ? [] : await db.MealEntryParts.AsNoTracking().Where(p => entries.Contains(p.EntryId)).ToListAsync(ct)).ToLookup(p => p.EntryId, p => new PartKnown(p.Number, p.DoneAt, p.StartAt));

    /// <summary>Whose usual time early steps go by: the meal's cook's when there's one, else the home's; without a meal, whoever is cooking it.</summary>
    public static async Task<string?> CookAsync(MiseDbContext db, Guid? mealEntryId, string? caller, CancellationToken ct)
    {
        if (mealEntryId is not { } id) return caller;
        var meal = await db.MealEntries.AsNoTracking().Where(m => m.Id == id).Select(m => m.WithEntryId).FirstOrDefaultAsync(ct) ?? id;
        var cooks = await db.MealEntryCooks.AsNoTracking().Where(c => c.EntryId == meal).Join(db.People, c => c.PersonId, p => p.Id, (_, p) => p.Subject).Take(2).ToListAsync(ct);
        return cooks is [var one] ? one : null;
    }

    /// <summary>
    /// The plan started at <paramref name="part"/> (0: <see cref="Default"/>), and the part that came to. A part the plan hasn't got is null.
    /// With an early part <paramref name="startedAt"/> is when that is.
    /// </summary>
    public static (CookPlan Plan, int Part)? Plan(CookPlanInput main, IReadOnlyList<CookPlanInput> dishes, int part, DateTimeOffset? startedAt)
    {
        CookPlan At(int n, bool planned = false) => CookPlanner.Together(
            planned ? main with { Days = main.Days with { AsPlanned = true } } : main, planned ? [.. dishes.Select(d => d with { Days = d.Days with { AsPlanned = true } })] : dishes,
            new CookedSoFar(n, new Dictionary<int, DateTimeOffset>(), startedAt));
        var plan = At(Math.Max(part, 1));
        if (plan.Parts.Count == 0) return part > 1 ? null : (plan, 1);
        if (part > plan.Steps.Max(s => s.Part)) return null;
        if (part > 0) return (plan, part);
        var first = Default(plan, main.ServeTime is null ? null : At(1, planned: true), main.Now, main.Days.Zone);
        return (first == 1 ? plan : At(first), first);
    }

    /// <summary>
    /// The first part nobody has said is done. When that couldn't be ready in time, it was surely done without saying so: the last part whose day has come.
    /// </summary>
    private static int Default(CookPlan plan, CookPlan? planned, DateTimeOffset now, TimeZoneInfo zone)
    {
        var last = plan.Steps.Max(s => s.Part);
        var first = plan.Parts.FirstOrDefault(p => p.DoneTime is null)?.Number ?? last;
        if (plan.ReadyTime is null || planned is null) return first;
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        return planned.Parts.LastOrDefault(p => p.Number >= first && Day(p.StartTime.ToDateTimeOffset()) <= Day(now))?.Number ?? first;
    }

    /// <summary>
    /// Between parts: something's finished, and nothing of what's left has been done or is anyone's. One whose recipe ends in a wait rests until it's finished.
    /// </summary>
    public static bool Resting(CookPlan plan)
    {
        if (plan.Parts.Count == 0) return false;
        var over = plan.Steps.Where(s => s.Timing.Kind == StepTimingKind.LongWait && s.DoneTime is not null).Select(s => s.Part).ToHashSet();
        return over.Count > 0 && !plan.Steps.Any(s => !over.Contains(s.Part) && (s.DoneTime is not null || s.ClaimedByPersonId.Length > 0));
    }

    /// <summary>
    /// What a resting cook waits for: the part to do next, and when the wait before it began. Null when nothing's left but the wait. The part's time can move
    /// while it's left undone; when the wait began doesn't.
    /// </summary>
    public static (CookPlanPart Part, DateTimeOffset Since)? Next(CookPlan plan)
    {
        if (!Resting(plan)) return null;
        var waits = plan.Steps.Where(s => s.Timing.Kind == StepTimingKind.LongWait && s.DoneTime is not null).ToList();
        var over = waits.Select(s => s.Part).ToHashSet();
        return plan.Parts.FirstOrDefault(p => !over.Contains(p.Number)) is { } next ? (next, waits.Max(s => s.DoneTime.ToDateTimeOffset())) : null;
    }

    /// <summary>Whether a cook with a wait begun still had something going on after <paramref name="since"/>: a step done, or the part it's at, or the last wait, not over before then.</summary>
    public static bool GoingSince(CookPlan plan, DateTimeOffset since)
    {
        var begun = plan.Steps.Where(s => s.Timing.Kind == StepTimingKind.LongWait && s.DoneTime is not null).ToList();
        if (plan.Parts.Count == 0 || begun.Count == 0) return false;
        if (plan.Steps.Any(s => s.DoneTime is not null && s.DoneTime.ToDateTimeOffset() >= since)) return true;
        var over = begun.Select(s => s.Part).ToHashSet();
        if (plan.Parts.FirstOrDefault(p => !over.Contains(p.Number)) is not { } next) return begun.Any(s => s.WaitEndTime?.ToDateTimeOffset() >= since);
        var end = next.EndTime.ToDateTimeOffset();
        if (next.WaitEndTime is null) return end >= since;
        // An early part nobody does is put off to today every day: it's over when it could last have been.
        var last = begun.Max(s => s.DoneTime.ToDateTimeOffset().AddMinutes(LongWait.Of(s.Timing)!.Longest)) + (end - next.StartTime.ToDateTimeOffset());
        return (end < last ? end : last) >= since;
    }

    /// <summary>The recipe one of the plan's early parts is of (its title; empty for a recipe by itself) and its number there; null for the last part.</summary>
    public static (string Dish, int Number)? Own(CookPlan plan, int part)
    {
        if (plan.Parts.FirstOrDefault(p => p.Number == part) is not { WaitEndTime: not null } it) return null;
        return (it.Dish, plan.Parts.Count(p => p.WaitEndTime is not null && p.Dish == it.Dish && p.Number <= part));
    }
}
