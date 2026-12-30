using Mise.Contracts.Recipes.V1;
using Mise.Server.Plans;

namespace Mise.Server.Cooking;

/// <summary>A step that's a long wait (<see cref="StepTimingKind.LongWait"/>): it ends one hands-on part of a recipe. Lengths are clock minutes, a day being 1440.</summary>
public sealed record LongWait(int Minutes, int Shortest, int Longest)
{
    public const int Least = 60;
    /// <summary>28 days: one wait, and a recipe's together. It's how far ahead a meal's first part can be, so how far ahead the plan and its reminders look.</summary>
    public const int Most = 28 * 1440;
    /// <summary>The days ahead of a part its meal can be: the waits, and a day for the hands-on time around them.</summary>
    public const int DaysAhead = 30;

    public static LongWait? Of(StepTiming? timing) => timing is not { Kind: StepTimingKind.LongWait } t ? null
        : new(t.WaitMinutes, t.ShortestMinutes > 0 ? t.ShortestMinutes : t.WaitMinutes, t.LongestMinutes > 0 ? t.LongestMinutes : t.WaitMinutes);

    public static bool Splits(Recipe recipe) => recipe.Method.Any(s => s.Timing?.Kind == StepTimingKind.LongWait);
}

/// <summary>What's known of one part of a recipe besides its steps: when it was finished, or when someone said it would start.</summary>
public sealed record PartKnown(int Number, DateTimeOffset? DoneAt = null, DateTimeOffset? MovedTo = null);

/// <summary>How a recipe with long waits is placed on its days.</summary>
public sealed record OverDays
{
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;
    /// <summary>The time of day early parts start, where the waits allow it.</summary>
    public TimeOnly EarlyAt { get; init; } = MiseSettings.EarlyStepsAt.Usually();
    /// <summary>When it's eaten, working forward: the day is worked out, the time is this.</summary>
    public TimeOnly EatAt { get; init; } = MiseSettings.EatAt.Usually();
    /// <summary>The part being started (1-based): those before it are over.</summary>
    public int From { get; init; } = 1;
    public IReadOnlyList<PartKnown> Known { get; init; } = [];
    /// <summary>As the plan would have it whatever the time is now: for what mustn't change by itself, such as which week's list buys for a part.</summary>
    public bool AsPlanned { get; init; }
}

public sealed record PartTime(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset Earliest, DateTimeOffset Latest, bool Moved, DateTimeOffset? DoneAt);

/// <param name="Parts">One per part, the last ending at <paramref name="Serve"/>.</param>
/// <param name="ReadyAt">Set when the waits can't be done by <paramref name="Serve"/>: the soonest it could be served, at the same time of day.</param>
public sealed record PartTimes(IReadOnlyList<PartTime> Parts, DateTimeOffset Serve, DateTimeOffset? ReadyAt);

/// <summary>
/// Places a recipe's hands-on parts on their days, back from when it's served. A wait is counted on the household's clock, so 3 days from
/// 6 pm is 6 pm whether or not the clocks change; hands-on time is real time. Within what the waits allow, an early part starts at the usual time of day
/// on the day nearest the wait the recipe prefers; else as near it as the day (7 am to 9 pm) allows; a wait with no give is kept exactly.
/// Pure; mirrored in <c>js/cook-calc.js</c> (<c>partTimes</c>), which <c>CookCalculatorTests</c> compares.
/// </summary>
public static class PartSchedule
{
    private const long Day = 1440;
    private const long DayStarts = 7 * 60;
    private const long DayEnds = 21 * 60;
    private const long Never = long.MaxValue / 4;

    /// <param name="lengths">Each part's hands-on minutes.</param>
    /// <param name="waits">The wait after each part but the last.</param>
    public static PartTimes Place(IReadOnlyList<int> lengths, IReadOnlyList<LongWait> waits, DateTimeOffset serve, DateTimeOffset now, OverDays days, DateTimeOffset? started = null)
    {
        var zone = days.Zone;
        var last = lengths.Count - 1;
        var finalStart = serve.AddMinutes(-lengths[last]);
        var known = days.Known.Where(k => k.Number >= 1 && k.Number <= last).GroupBy(k => k.Number - 1).ToDictionary(g => g.Key, g => g.First());
        var from = Math.Clamp(days.From - 1, 0, last);

        // What's over, and when it ended if that's known: the part being started now has its end already.
        var ends = new DateTimeOffset?[last + 1];
        foreach (var (i, k) in known) ends[i] = k.DoneAt;
        if (started is { } begun && from < last && ends[from] is null) ends[from] = begun.AddMinutes(lengths[from]);
        var over = Enumerable.Range(0, last).LastOrDefault(i => ends[i] is not null, -1);
        var first = Math.Max(over + 1, from);
        var after = first == over + 1 && over >= 0 ? Wall(ends[over]!.Value, zone) : (long?)null;

        var today = days.AsPlanned ? -Never : Wall(now, zone) / Day * Day;
        var final = Wall(finalStart, zone);

        // Between them the bounds say where each part may start: high and low back from the meal, soonest and latest on from what's done.
        long[] low = new long[last + 1], high = new long[last + 1], soonest = new long[last + 1], latest = new long[last + 1];
        var pins = new long?[last + 1];
        void Bound()
        {
            low[last] = high[last] = final;
            for (var i = last - 1; i >= 0; i--)
            {
                low[i] = pins[i] ?? low[i + 1] - waits[i].Longest - lengths[i];
                high[i] = pins[i] ?? high[i + 1] - waits[i].Shortest - lengths[i];
            }

            for (var i = first; i <= last; i++)
            {
                (soonest[i], latest[i]) = i > first ? (soonest[i - 1] + lengths[i - 1] + waits[i - 1].Shortest, latest[i - 1] + lengths[i - 1] + waits[i - 1].Longest)
                    : after is { } end ? (end + waits[over].Shortest, end + waits[over].Longest) : (-Never, Never);
                if (i == first) soonest[i] = Math.Max(soonest[i], today);
                if (pins[i] is { } pin) soonest[i] = latest[i] = pin;
            }
        }

        Bound();
        for (var i = first; i < last; i++)
        {
            if (!known.TryGetValue(i, out var k) || k.MovedTo is not { } moved || Wall(moved, zone) < today) continue;
            var (a, b) = (Math.Max(low[i], soonest[i]), Math.Min(high[i], latest[i]));
            if (a > b) continue;
            pins[i] = Math.Clamp(Wall(moved, zone), a, b);
            Bound();
        }

        // The soonest the last part could start: from what's done, else from now.
        DateTimeOffset? ready = null;
        if (!days.AsPlanned && (first < last || after is not null))
        {
            var could = after is { } end ? end + waits[over].Shortest : -Never;
            if (first < last) could = Math.Max(could, Wall(now, zone));
            for (var i = first; i < last; i++) could += lengths[i] + waits[i].Shortest;
            if (could > final + 1)
            {
                var served = Wall(serve, zone);
                var wait = could + lengths[last] - served;
                ready = At(served + (wait + Day - 1) / Day * Day, zone);
            }
        }

        var starts = new long[last + 1];
        starts[last] = final;
        var usual = (long)days.EarlyAt.ToTimeSpan().TotalMinutes;
        if (ready is null)
        {
            for (var i = last - 1; i >= first; i--)
            {
                var a = Math.Max(starts[i + 1] - waits[i].Longest - lengths[i], soonest[i]);
                var b = Math.Min(starts[i + 1] - waits[i].Shortest - lengths[i], latest[i]);
                // Straight after something that's done, it's that wait that counts; else the one before what follows it.
                var preferred = i == first && after is { } end ? end + waits[over].Minutes : starts[i + 1] - waits[i].Minutes - lengths[i];
                // A day that's gone by: what's left of today, as late as it can be.
                starts[i] = a >= b ? Math.Max(b, soonest[i]) : pins[i] ?? Nearest(a, b, preferred, usual, preferred < today ? b : preferred);
            }
        }
        else
        {
            // Too late: the next part today, at the usual time, and the rest as soon as they can follow it.
            for (var i = first; i < last; i++)
                starts[i] = i > first ? starts[i - 1] + lengths[i - 1] + waits[i - 1].Shortest : Math.Max(soonest[i], today + usual);
        }

        // Parts that are over: when they were, or when they'd have been.
        for (var i = first - 1; i >= 0; i--)
            starts[i] = ends[i] is { } done ? Wall(done, zone) - lengths[i] : Math.Min(high[i], starts[i + 1] - waits[i].Shortest - lengths[i]);

        var parts = new List<PartTime>();
        for (var i = 0; i <= last; i++)
        {
            var start = i == last ? finalStart : ends[i] is { } done ? done.AddMinutes(-lengths[i]) : At(starts[i], zone);
            // How far it may be moved, whatever the others are doing now: they follow.
            var pinned = pins[i];
            pins[i] = null;
            Bound();
            var (a, b) = i < first || i == last ? (starts[i], starts[i]) : (Math.Max(low[i], soonest[i]), Math.Min(high[i], latest[i]));
            pins[i] = pinned;
            parts.Add(new PartTime(start, start.AddMinutes(lengths[i]), At(Math.Min(a, b), zone), At(Math.Max(a, b), zone), pinned is not null, i < last && known.TryGetValue(i, out var k) ? k.DoneAt : null));
        }

        return new PartTimes(parts, serve, ready);
    }

    /// <summary>When to serve what's started now: each part after it as near the wait the recipe prefers as its usual time of day allows, the last served at <see cref="OverDays.EatAt"/>.</summary>
    public static DateTimeOffset ServeFrom(IReadOnlyList<int> lengths, IReadOnlyList<LongWait> waits, DateTimeOffset start, OverDays days)
    {
        var last = lengths.Count - 1;
        var from = Math.Clamp(days.From - 1, 0, last);
        if (from == last) return start.AddMinutes(lengths[last]);
        var end = Wall(start.AddMinutes(lengths[from]), days.Zone);
        for (var i = from + 1; i < last; i++)
            end = Nearest(end + waits[i - 1].Shortest, end + waits[i - 1].Longest, end + waits[i - 1].Minutes, (long)days.EarlyAt.ToTimeSpan().TotalMinutes, end + waits[i - 1].Minutes) + lengths[i];
        var over = waits[last - 1];
        var served = end + over.Minutes + lengths[last];
        return At(Nearest(end + over.Shortest + lengths[last], end + over.Longest + lengths[last], served, (long)days.EatAt.ToTimeSpan().TotalMinutes, served), days.Zone);
    }

    /// <summary>The moment from <paramref name="a"/> to <paramref name="b"/> at the usual time of day, on the day nearest what's preferred (the earlier on a tie); else the nearest to <paramref name="otherwise"/> that's in the day; else the end nearest the day.</summary>
    private static long Nearest(long a, long b, long preferred, long usual, long otherwise)
    {
        if (a >= b) return a;
        var best = Never;
        for (var at = a / Day * Day + usual; at <= b; at += Day)
            if (at >= a && (best == Never || Math.Abs(at - preferred) < Math.Abs(best - preferred))) best = at;
        if (best != Never) return best;
        for (var day = a / Day * Day; day <= b; day += Day)
        {
            var (from, to) = (Math.Max(a, day + DayStarts), Math.Min(b, day + DayEnds));
            if (from > to) continue;
            var at = Math.Clamp(otherwise, from, to);
            if (best == Never || Math.Abs(at - otherwise) < Math.Abs(best - otherwise)) best = at;
        }

        return best != Never ? best : AwayFromDay(a) < AwayFromDay(b) ? a : b;
    }

    private static long AwayFromDay(long wall)
    {
        var time = wall % Day;
        return time < DayStarts ? DayStarts - time : Math.Max(0, time - DayEnds);
    }

    /// <summary>Whole minutes on the household's clock.</summary>
    private static long Wall(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).DateTime.Ticks / TimeSpan.TicksPerMinute;

    private static DateTimeOffset At(long wall, TimeZoneInfo zone)
    {
        var local = new DateTime(wall * TimeSpan.TicksPerMinute);
        return ServeTimes.At(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), zone).ToUniversalTime();
    }
}
