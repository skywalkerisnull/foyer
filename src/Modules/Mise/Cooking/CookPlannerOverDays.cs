using Google.Protobuf.WellKnownTypes;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;

namespace Mise.Server.Cooking;

/// <summary>
/// A recipe with long waits (ADR-0011): split at them into hands-on parts, each laid out back from its own end as a whole recipe is from the serve time,
/// and placed on its day by <see cref="PartSchedule"/>. A wait's step belongs to the part before it: it starts when that part's hands-on steps are over.
/// </summary>
public static partial class CookPlanner
{
    /// <summary>Prep and cook times longer than this count the waits too, so they say nothing about the hands-on time.</summary>
    private const int MostHandsOn = 720;

    /// <summary>A part's steps (0-based, <paramref name="To"/> not one of them) and the wait it ends in; the last part has none, and no steps when the recipe ends in a wait.</summary>
    private sealed record Part(int From, int To, LongWait? Wait, string Name);

    private static List<Part> Split(Recipe recipe)
    {
        var parts = new List<Part>();
        var from = 0;
        for (var i = 0; i < recipe.Method.Count; i++)
        {
            if (LongWait.Of(recipe.Method[i].Timing) is not { } wait) continue;
            parts.Add(new Part(from, i + 1, wait, recipe.Method[i].Timing.PartName));
            from = i + 1;
        }

        parts.Add(new Part(from, recipe.Method.Count, null, ""));
        return parts;
    }

    /// <summary>How long each of the recipe's parts takes by its steps, and the waits between them: what <see cref="PartSchedule"/> places. One part for a recipe with no long wait.</summary>
    private static (List<Part> Parts, int RoastPart, int[] Lengths, LongWait[] Waits) Measure(CookPlanInput input, int grams)
    {
        var recipe = input.Recipe;
        var parts = Split(recipe);
        // The roast is timed for the end of the part it's in: the last, unless it's roasted ahead.
        var roastPart = parts.FindLastIndex(p => Enumerable.Range(p.From, p.To - p.From).Any(i => recipe.Method[i].Timing?.Kind == StepTimingKind.RoastGuide));
        if (roastPart < 0) roastPart = parts.Count - 1;
        var end = DateTimeOffset.UnixEpoch.AddYears(50);
        var lengths = parts.Select((_, p) => (int)Math.Round((end - LayOut(input, grams, parts, p, roastPart, end).Begins).TotalMinutes)).ToArray();
        return (parts, roastPart, lengths, [.. parts.Where(p => p.Wait is not null).Select(p => p.Wait!)]);
    }

    /// <summary>One part's steps on the clock, back from its end.</summary>
    private static (DateTimeOffset Begins, RoastPlan? Roast, List<(Timed Step, DateTimeOffset Start)> Steps) LayOut(CookPlanInput input, int grams, List<Part> parts, int p, int roastPart, DateTimeOffset end)
    {
        var recipe = input.Recipe;
        var part = parts[p];
        var profile = recipe.RoastProfileId.Length > 0 ? input.Profile : null;
        var roast = profile is null || p != roastPart ? null : RoastCalculator.Plan(profile, grams, input.Doneness, end, input.Heats);
        var steps = Enumerable.Range(part.From, part.To - part.From).Select(i => Time(i + 1, recipe.Method[i], recipe.Method[i].Text, input, profile, roast, grams)).ToList();
        var starts = new DateTimeOffset[steps.Count];
        var cursor = end;
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            if (steps[i].Pinned is { } pinned) (starts[i], cursor) = (pinned, pinned < cursor ? pinned : cursor);
            else starts[i] = cursor = cursor.AddMinutes(-steps[i].Step.Minutes);
        }

        var firstTimed = steps.FindIndex(s => s.Pinned is not null || s.Step.Minutes > 0);
        var begins = steps.Select((s, i) => s.Pinned is not null || s.Step.Minutes > 0 ? starts[i] : end).Append(end).Min();
        foreach (var r in roast?.Steps ?? []) if (r.StartTime.ToDateTimeOffset() is var at && at < begins) begins = at;
        // The recipe's prep is its first part's, and its cooking the last's.
        var said = (p == 0 ? Said(recipe.PrepMinutes) : 0) + (p == parts.Count - 1 ? Said(recipe.CookMinutes) : 0);
        if (said > (end - begins).TotalMinutes) begins = end.AddMinutes(-said);
        var handsOn = steps.Count - (part.Wait is null ? 0 : 1);
        for (var i = 0; i < (firstTimed < 0 ? handsOn : firstTimed); i++) starts[i] = begins;
        return (begins, roast, [.. steps.Zip(starts)]);
    }

    private static int Said(int minutes) => minutes is > 0 and <= MostHandsOn ? minutes : 0;

    /// <summary>When each part of the recipe is, without the rest of its plan. Null for a recipe with no long wait.</summary>
    public static (IReadOnlyList<string> Names, IReadOnlyList<LongWait> Waits, PartTimes Times, IReadOnlyList<int> FirstSteps)? Parts(CookPlanInput input, DateTimeOffset serve)
    {
        if (!LongWait.Splits(input.Recipe)) return null;
        var (parts, _, lengths, waits) = Measure(input, NeedsWeight(input.Recipe) ? input.WeightGrams : 0);
        return ([.. parts.Select(p => p.Name)], waits, PartSchedule.Place(lengths, waits, serve, input.Now, input.Days, input.StartTime), [.. parts.Select(p => p.From)]);
    }

    private static CookPlan OverDaysPlan(CookPlanInput input, int servings, double scale, int grams)
    {
        var (parts, roastPart, lengths, waits) = Measure(input, grams);
        var from = Math.Clamp(input.Days.From, 1, parts.Count);
        var serve = input.ServeTime ?? PartSchedule.ServeFrom(lengths, waits, input.StartTime ?? input.Now, input.Days with { From = from });
        var started = from < parts.Count ? input.StartTime ?? (input.ServeTime is null ? input.Now : null) : null;
        return Placed(input, servings, scale, grams, parts, roastPart, PartSchedule.Place(lengths, waits, serve, input.Now, input.Days with { From = from }, started), from);
    }

    /// <summary>The plan with every wait just as the recipe likes it and nothing done: only its steps' order is used.</summary>
    private static CookPlan Nominal(CookPlanInput input, DateTimeOffset serve)
    {
        input = input with { ServeTime = serve, StartTime = null };
        if (!LongWait.Splits(input.Recipe)) return Plan(input);
        var grams = NeedsWeight(input.Recipe) ? input.WeightGrams : 0;
        var (parts, roastPart, lengths, waits) = Measure(input, grams);
        var times = new PartTime[parts.Count];
        var end = serve;
        for (var p = parts.Count - 1; p >= 0; p--)
        {
            var start = end.AddMinutes(-lengths[p]);
            times[p] = new PartTime(start, end, start, start, false, null);
            if (p > 0) end = start.AddMinutes(-waits[p - 1].Minutes);
        }

        return Placed(input, 1, 1, grams, parts, roastPart, new PartTimes(times, serve, null), 1);
    }

    private static CookPlan Placed(CookPlanInput input, int servings, double scale, int grams, List<Part> parts, int roastPart, PartTimes times, int from)
    {
        var steps = new List<Timed>();
        var starts = new List<DateTimeOffset>();
        RoastPlan? roast = null;
        for (var p = 0; p < parts.Count; p++)
        {
            var laid = LayOut(input, grams, parts, p, roastPart, times.Parts[p].End);
            roast ??= laid.Roast;
            foreach (var (step, start) in laid.Steps)
            {
                step.Step.Part = p + 1;
                step.Step.Text = Recipes.StepText.Show(step.Step.Text, input.Recipe.Ingredients, scale, input.Picks, input.Size, input.Bases(scale));
                steps.Add(step);
                starts.Add(start);
            }

            if (parts[p].Wait is not null)
            {
                starts[^1] = times.Parts[p].DoneAt ?? times.Parts[p].End;
                steps[^1].Step.WaitEndTime = Timestamp.FromDateTimeOffset(times.Parts[p + 1].Start);
            }
        }

        var begins = times.Parts.Skip(from - 1).FirstOrDefault(p => p.DoneAt is null)?.Start ?? times.Parts[^1].Start;
        var plan = Made(input, servings, scale, grams, roast, begins, times.Serve, steps, starts);
        for (var p = 0; p < parts.Count; p++)
        {
            // A recipe that ends in its wait has nothing left to do after it.
            if (parts[p].From == parts[p].To) continue;
            var (time, wait) = (times.Parts[p], parts[p].Wait);
            plan.Parts.Add(new CookPlanPart
            {
                Number = p + 1, Name = parts[p].Name, StartTime = Timestamp.FromDateTimeOffset(time.Start), EndTime = Timestamp.FromDateTimeOffset(time.End),
                DoneTime = time.DoneAt is { } done ? Timestamp.FromDateTimeOffset(done) : null,
                WaitEndTime = wait is null ? null : Timestamp.FromDateTimeOffset(times.Parts[p + 1].Start),
            });
        }

        if (times.ReadyAt is { } ready) plan.ReadyTime = Timestamp.FromDateTimeOffset(ready);
        return plan;
    }

    /// <summary>A whole meal's parts: each dish's early ones in the order of their first steps, then every dish's last together. Renumbers the steps' parts.</summary>
    private static void JoinParts(CookPlan meal, IReadOnlyList<CookPlan> plans, IReadOnlyList<CookPlanInput> inputs)
    {
        meal.Parts.Clear();
        meal.ReadyTime = null;
        var numbers = new Dictionary<(string Dish, int Part), int>();
        for (var d = 0; d < plans.Count; d++)
            if (plans[d].ReadyTime is { } ready && (meal.ReadyTime is null || ready.ToDateTimeOffset() > meal.ReadyTime.ToDateTimeOffset())) meal.ReadyTime = ready;

        foreach (var step in meal.Steps)
        {
            var d = inputs.ToList().FindIndex(i => i.Recipe.Title == step.Dish);
            if (plans[d].Parts.FirstOrDefault(p => p.Number == step.Part) is not { WaitEndTime: not null } part) continue;
            if (numbers.TryAdd((step.Dish, step.Part), numbers.Count + 1))
            {
                var joined = part.Clone();
                joined.Number = numbers.Count;
                joined.Dish = step.Dish;
                meal.Parts.Add(joined);
            }
        }

        var last = numbers.Count + 1;
        foreach (var step in meal.Steps) step.Part = numbers.GetValueOrDefault((step.Dish, step.Part), last);
        var final = meal.Steps.Where(s => s.Part == last).ToList();
        if (final.Count == 0) return;
        var begins = plans.Select(p => p.Parts.Count == 0 ? p.StartTime : p.Parts.FirstOrDefault(x => x.WaitEndTime is null)?.StartTime).OfType<Timestamp>().Min(t => t.ToDateTimeOffset());
        meal.Parts.Add(new CookPlanPart { Number = last, StartTime = Timestamp.FromDateTimeOffset(begins), EndTime = meal.ServeTime });
    }

    /// <summary>
    /// <see cref="Together"/>, or <see cref="Plan"/> with no dishes, for a meal some of which is done: the plan's own part and step numbers say which, and they're
    /// turned into each recipe's.
    /// </summary>
    public static CookPlan Together(CookPlanInput main, IReadOnlyList<CookPlanInput> dishes, CookedSoFar sofar)
    {
        if (SoFar(main, dishes, sofar) is not { } worked) return Together(main, dishes);
        return Together(worked[0], [.. worked.Skip(1)]);
    }

    /// <summary>
    /// As <see cref="Together(CookPlanInput, IReadOnlyList{CookPlanInput}, CookedSoFar)"/>, for a cook no planned meal has a time for: when it can't be ready by its serve time (the
    /// recipe was given a wait since, or a part was done late), or has none, it's served when its waits say, at the same time of day. Counted from what's done, so it stays
    /// put however often it's worked out.
    /// </summary>
    public static CookPlan TogetherWhenReady(CookPlanInput main, IReadOnlyList<CookPlanInput> dishes, CookedSoFar sofar)
    {
        if (SoFar(main, dishes, sofar) is not { } worked) return Together(main, dishes);
        CookPlan At(DateTimeOffset? serve) => Together(worked[0] with { ServeTime = serve }, [.. worked.Skip(1)]);
        CookPlan? plan = null;
        if (main.ServeTime is { } wanted && (plan = At(wanted)).ReadyTime is null) return plan;
        foreach (var late in new[] { false, true })
        {
            var serve = worked.Where(i => LongWait.Splits(i.Recipe)).Select(i => ServeWhenReady(i, main, late)).Max();
            if ((plan = At(serve)).ReadyTime is null) break;
        }

        return plan!;
    }

    /// <summary>When a recipe over days could be served, on from the last wait begun; or, <paramref name="late"/>, with the part after that one only starting now.</summary>
    private static DateTimeOffset ServeWhenReady(CookPlanInput input, CookPlanInput main, bool late)
    {
        var (parts, _, lengths, waits) = Measure(input, NeedsWeight(input.Recipe) ? input.WeightGrams : 0);
        var days = input.Days;
        if (main.ServeTime is { } wanted) days = days with { EatAt = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(wanted, days.Zone).DateTime) };
        var from = Math.Clamp(days.From, 1, parts.Count);
        var over = days.Known.Where(k => k.DoneAt is not null && k.Number < parts.Count).MaxBy(k => k.Number);
        if (over is null || over.Number < from)
            return PartSchedule.ServeFrom(lengths, waits, late ? input.Now : input.StartTime ?? main.StartTime ?? input.Now, days with { From = from });
        var done = over.DoneAt!.Value;
        if (!late || over.Number + 1 >= parts.Count) return PartSchedule.ServeFrom(lengths, waits, done.AddMinutes(-lengths[over.Number - 1]), days with { From = over.Number });
        var soonest = done.AddMinutes(waits[over.Number - 1].Shortest);
        return PartSchedule.ServeFrom(lengths, waits, soonest > input.Now ? soonest : input.Now, days with { From = over.Number + 1 });
    }

    /// <summary>Each recipe as an input that knows what's done of it; null when none goes over days.</summary>
    private static List<CookPlanInput>? SoFar(CookPlanInput main, IReadOnlyList<CookPlanInput> dishes, CookedSoFar sofar)
    {
        List<CookPlanInput> inputs = [main, .. dishes];
        if (!inputs.Any(i => LongWait.Splits(i.Recipe))) return null;

        // The numbers never depend on what's done, so any plan of it has them.
        var numbered = Together(main with { ServeTime = main.ServeTime ?? main.Now, StartTime = null }, [.. dishes.Select(d => d with { ServeTime = main.ServeTime ?? main.Now, StartTime = null })]);
        var lastPart = numbered.Steps.Where(s => s.Timing.Kind == StepTimingKind.LongWait).Select(s => s.Part).DefaultIfEmpty(0).Max() + 1;
        return [.. inputs.Select(input =>
        {
            if (!LongWait.Splits(input.Recipe)) return input with { StartTime = sofar.StartPart < lastPart ? null : input.StartTime };
            var waits = numbered.Steps.Where(s => s.Timing.Kind == StepTimingKind.LongWait && (dishes.Count == 0 || s.Dish == input.Recipe.Title)).ToList();
            var known = input.Days.Known.ToDictionary(k => k.Number);
            for (var i = 0; i < waits.Count; i++)
                if (sofar.WaitsDone.TryGetValue(waits[i].Number, out var at)) known[i + 1] = new PartKnown(i + 1, at);
            var mine = waits.FindIndex(w => w.Part == sofar.StartPart);
            return input with
            {
                StartTime = sofar.StartPart >= lastPart ? input.StartTime : mine >= 0 ? sofar.StartedAt : null,
                Days = input.Days with { From = 1 + waits.Count(w => w.Part < sofar.StartPart), Known = [.. known.Values] },
            };
        })];
    }
}
