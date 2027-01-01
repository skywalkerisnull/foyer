using System.Globalization;
using Potager.Contracts.Garden.V1;

namespace Potager.Rules;

/// <summary>Kept in the database: only ever added to.</summary>
public enum JobSort : short { Water = 1, Feed = 2, Sow = 3, Harvest = 4, Fill = 5, FirstFill = 6, SprayAgain = 7, Chore = 8, WaterIn = 9 }

/// <summary>The same job has the same key each time it comes round: "water-018f…".</summary>
public readonly record struct JobKey(JobSort Sort, Guid About)
{
    public override string ToString() => $"{Sort.ToString().ToLowerInvariant()}-{About}";

    public static JobKey? Parse(string text) =>
        text.Split('-', 2) is [var sort, var about] && Guid.TryParse(about, out var id) && Enum.GetValues<JobSort>().Where(s => s.ToString().Equals(sort, StringComparison.OrdinalIgnoreCase)).ToList() is [var found]
            ? new(found, id) : null;
}

/// <summary>How many days a job waits, or comes early by, as the home has it (<see cref="GardenSettings"/>).</summary>
/// <param name="LookAgain">After picking, before it's worth looking again.</param>
/// <param name="NearlyReady">Before it's ready, to look at it.</param>
public sealed record JobTimes(int LookAgain, int NearlyReady, int LastWeeks)
{
    public static JobTimes Usual { get; } = new(7, 7, SowingWindow.LastWeeks);
}

/// <param name="Growing">The names of what's in it.</param>
/// <param name="Area">Which area it's in, when there's more than one.</param>
/// <param name="Since">When there was first something to look after: its oldest planting, or the day a tree was added. Null when there's nothing.</param>
public sealed record BedToTend(Guid Id, string Name, IReadOnlyList<string> Growing, int? WaterEveryDays, int? FeedEveryWeeks, DateOnly? Since, string Area = "");

/// <param name="Level">Null when nothing can be worked out, and then there's no job.</param>
/// <param name="LowFrom">When it was first seen to need filling, by the clock at home; null when it hasn't been until now.</param>
/// <param name="EmptyFrom">When it was first probably empty.</param>
public sealed record BoxToFill(Guid Id, string Name, Level? Level, string Area = "", bool NeverFilled = false, DateTimeOffset? LowFrom = null, DateTimeOffset? EmptyFrom = null);

/// <param name="Whole">It goes in as a seedling, a clove or a cutting rather than as seed.</param>
/// <param name="LastStarted">The latest any of it went in.</param>
/// <param name="EveryDays">How long after one lot the next is sown.</param>
/// <param name="Advised">What's said of starting it today; null, and its months are all there is to go by.</param>
public sealed record PlantToSow(Guid Id, string Name, bool Whole, SowingWindow? Window, DateOnly? LastStarted, int? EveryDays = null, Advised? Advised = null);

/// <param name="Held">What a spray says of picking it today.</param>
public sealed record PlantToPick(Guid PlantingId, string Name, string? Bed, DateOnly? ReadyOn, DateOnly? LastPicked, string Area = "", Held? Held = null);

/// <summary>A spray that's the latest of its product on something still growing.</summary>
/// <param name="From">The first day its label allows another.</param>
public sealed record SprayToRepeat(Guid SprayId, string Product, string Where, DateOnly On, DateOnly From);

/// <param name="From">The first day of this time round. It stays while the job waits, and is another when it comes round again.</param>
/// <param name="WorseFrom">For a box to fill, when it was first seen to be probably empty.</param>
/// <param name="SeenFrom">For a box to fill, the moment it was first seen to need it.</param>
public sealed record DueJob(JobKey Key, string Title, string Detail, bool Pressing, DateOnly From, DateTimeOffset? WorseFrom = null, DateTimeOffset? SeenFrom = null, bool CheckLabel = false);

/// <summary>
/// What there is to do today, worked out from the garden each time it's asked for. Nothing is stored but the ticks, so a job can't be left over
/// from something that has changed.
/// </summary>
public static class JobRules
{
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    /// <param name="ticked">The last day each job was ticked off.</param>
    /// <param name="boxes">Wicking boxes, which aren't watered every so many days.</param>
    /// <param name="rained">What fell yesterday and today, in millimetres, where that's known.</param>
    /// <param name="sprays">What might be sprayed again.</param>
    /// <param name="sprayAhead">How many days before that's allowed to say so.</param>
    public static IReadOnlyList<DueJob> Due(IEnumerable<BedToTend> beds, IEnumerable<PlantToSow> plants, IEnumerable<PlantToPick> plantings, IReadOnlyDictionary<JobKey, DateOnly> ticked, DateOnly today,
        IReadOnlyCollection<BoxToFill>? boxes = null, (double? Yesterday, double? Today) rained = default, IEnumerable<SprayToRepeat>? sprays = null, int sprayAhead = 2, JobTimes? times = null)
    {
        ArgumentNullException.ThrowIfNull(ticked);
        times ??= JobTimes.Usual;
        DateOnly? Last(JobKey key) => ticked.TryGetValue(key, out var on) ? on : null;
        // Without an estimate it's watered as it was.
        var wicking = (boxes ?? []).Where(b => b.Level is not null).Select(b => b.Id).ToHashSet();
        var jobs = (boxes ?? []).Select(b => Fill(b, today)).Append(First([.. (boxes ?? []).Where(b => b.NeverFilled)], today)).Concat(plantings.Select(p => Pick(p, Last(new(JobSort.Harvest, p.PlantingId)), today, times)))
            .Concat(plants.Select(p => Sow(p, Last(new(JobSort.Sow, p.Id)), today, times.LastWeeks)))
            .Concat(beds.SelectMany(b => (DueJob?[])
            [
                wicking.Contains(b.Id) ? null : Rained(Tend(b, JobSort.Water, "Water", b.WaterEveryDays, b.WaterEveryDays, "day", Last(new(JobSort.Water, b.Id)), today), rained),
                Tend(b, JobSort.Feed, "Feed", b.FeedEveryWeeks * 7, b.FeedEveryWeeks, "week", Last(new(JobSort.Feed, b.Id)), today),
            ])).Concat((sprays ?? []).Select(s => Again(s, Last(new(JobSort.SprayAgain, s.SprayId)), sprayAhead, today)));
        return [.. jobs.OfType<DueJob>().OrderByDescending(j => j.Pressing)];
    }

    /// <summary>One line, however many there are. It's about the newest of them, so another box is something new to say.</summary>
    private static DueJob? First(IReadOnlyList<BoxToFill> boxes, DateOnly today) => boxes.Count == 0 ? null
        : new(new(JobSort.FirstFill, boxes.Max(b => b.Id)), boxes.Count == 1 ? $"Say when you filled {boxes[0].Name}" : "Say when you filled your wicking boxes",
            $"{(boxes.Count == 1 ? boxes[0].Area.Length == 0 ? "" : boxes[0].Area + ". " : string.Join(", ", boxes.Select(b => b.Name)) + ". ")}Fill {(boxes.Count == 1 ? "it" : "them")} once and say so, and we'll say when {(boxes.Count == 1 ? "it needs" : "they need")} it next", false, today);

    /// <summary>From the day before it's low, or before a hot day it wouldn't see out.</summary>
    private static DueJob? Fill(BoxToFill box, DateOnly today) => box.Level is { FillBy: { } by } level && by <= today
        ? new(new(JobSort.Fill, box.Id), Fills + box.Name, $"{(box.Area.Length == 0 ? "" : box.Area + ". ")}{Capital(Reservoir.About(level.Left))}, by our estimate{(level.Hot is null ? "" : ". Hot days coming")}", level.Empty, box.LowFrom is { } low ? DateOnly.FromDateTime(low.DateTime) : today, box.EmptyFrom, box.LowFrom) : null;

    /// <summary>Said, and left to them: a shower isn't always enough.</summary>
    private static DueJob? Rained(DueJob? job, (double? Yesterday, double? Today) rained) =>
        job is null ? null : rained.Today >= Reservoir.RainThatCounts ? job with { Detail = $"{job.Detail}. About {rained.Today:0} mm of rain today" } : rained.Yesterday >= Reservoir.RainThatCounts ? job with { Detail = $"{job.Detail}. It rained {rained.Yesterday:0} mm yesterday" } : job;

    private static DueJob? Pick(PlantToPick p, DateOnly? ticked, DateOnly today, JobTimes times)
    {
        if (p.ReadyOn is not { } ready || today < ready.AddDays(-times.NearlyReady) || p.Held?.Until is not null) return null;
        var key = new JobKey(JobSort.Harvest, p.PlantingId);
        var last = p.LastPicked is { } picked && (ticked is null || picked > ticked) ? picked : ticked;
        var where = $"{p.Held?.Says(today)} {(p.Bed is null ? "" : $"{In(p.Bed, p.Area)}. ")}".TrimStart();
        if (today < ready)
        {
            // Looked at already, or picked early.
            return last >= ready.AddDays(-times.NearlyReady) ? null : new(key, $"{Name(p.Name, true)}: nearly ready", $"{where}From {Day(ready, today)}", false, ready);
        }

        // A tick puts off what's still a warning for a week at most.
        var again = p.Held is null ? times.LookAgain : Math.Min(times.LookAgain, JobTimes.Usual.LookAgain);
        // A look before it was ready doesn't count now that it is.
        if (last >= ready && today < last.Value.AddDays(again)) return null;
        var from = last >= ready ? last.Value.AddDays(again) : ready;
        // Nobody knows how long it has to wait, so it isn't said to be ready.
        if (p.Held is not null) return new(key, CheckLabel(p.Name), where.TrimEnd(' ', '.'), true, from, CheckLabel: true);
        return new(key, $"Pick {Name(p.Name)}", where + (last >= ready ? $"Last picked {Day(last.Value, today)}" : ready == today ? "Ready from today" : $"Ready since {Day(ready, today)}"), true, from);
    }

    /// <summary>Of something that's ready by its dates, sprayed with something whose days nobody has said.</summary>
    public static string CheckLabel(string plant) => $"{Name(plant, true)}: check the label before picking";

    /// <summary>Never pressing: whether it needs it is theirs to say. Left alone this time, it's gone until it's sprayed again.</summary>
    private static DueJob? Again(SprayToRepeat s, DateOnly? ticked, int ahead, DateOnly today) => ticked is not null || today < s.From.AddDays(-ahead) ? null
        : new(new(JobSort.SprayAgain, s.SprayId), $"Spray again: {s.Product} on {s.Where}", $"Last sprayed {Day(s.On, today)}. Its label allows it from {Day(s.From, today)}", false, s.From.AddDays(-ahead));

    private static DueJob? Sow(PlantToSow p, DateOnly? ticked, DateOnly today, int lastWeeks)
    {
        if (p.Advised?.Advice is Advice.Wait or Advice.Soon) return null;
        if (Succession.Due(p.Window, p.EveryDays, p.LastStarted, ticked, today) is { } again) return new(new(JobSort.Sow, p.Id), $"{(p.Whole ? "Plant" : "Sow")} more {Name(p.Name)}", $"The last lot went in {(again.Ago == 1 ? "yesterday" : $"{again.Ago} days ago")}", false, again.From);
        // What can go in all year has no time it must.
        if (p.Window is not { } window || window.Around(today) is not { } open || p.LastStarted >= open.First || ticked >= open.First) return null;
        var pressing = window.IsLastWeeks(today, lastWeeks);
        return new(new(JobSort.Sow, p.Id), SowTitle(p.Name, p.Whole), p.Advised is { Advice: Advice.NowUnderCover, Why: var cover } ? cover : $"{(pressing ? "Last weeks: until" : "Until")} {Day(open.Last, today)}", pressing, open.First);
    }

    public static string SowTitle(string plant, bool whole) => $"{(whole ? "Plant" : "Sow")} {Name(plant)}";

    private static DueJob? Tend(BedToTend bed, JobSort sort, string verb, int? days, int? every, string unit, DateOnly? ticked, DateOnly today)
    {
        if (days is not > 0 || bed.Since is not { } since) return null;
        // From before what's there now went in says nothing about it.
        var last = ticked >= since ? ticked : null;
        if (last is { } done ? today < done.AddDays(days.Value) : today < since) return null;
        var how = every == 1 ? $"Every {unit}" : $"Every {every} {unit}s";
        return new(new(sort, bed.Id), $"{verb} {bed.Name}", $"{(bed.Area.Length == 0 ? "" : bed.Area + ". ")}{(bed.Growing.Count == 0 ? "" : string.Join(", ", bed.Growing) + ". ")}{how}{(last is null ? "" : $", last done {Day(last.Value, today)}")}", false, last?.AddDays(days.Value) ?? since);
    }

    public const string Fills = "Fill ";

    /// <summary>"Box 1, Box 2 and Box 3".</summary>
    public static string List(IReadOnlyList<string> names) => names.Count < 2 ? string.Concat(names) : string.Join(", ", names.SkipLast(1)) + " and " + names[^1];

    /// <summary>"Small box 2, Patio": a bed, and its area when there's more than one.</summary>
    public static string In(string bed, string area) => area.Length == 0 ? bed : $"{bed}, {area}";

    /// <summary>"yesterday", "Thursday 3 December", with the year when it's another.</summary>
    public static string Day(DateOnly day, DateOnly today) => (day.DayNumber - today.DayNumber) switch
    {
        0 => "today",
        1 => "tomorrow",
        -1 => "yesterday",
        _ => day.ToString(day.Year == today.Year || Math.Abs(day.DayNumber - today.DayNumber) < 180 ? "dddd d MMMM" : "d MMMM yyyy", Here),
    };

    private static string Capital(string words) => char.ToUpper(words[0], Here) + words[1..];

    /// <summary>In a sentence: "tomatoes" and "snow peas". A name with another capital in it is left as it is: "Thai Basil".</summary>
    public static string Name(string plant, bool first = false) => first || plant.Length < 2 || plant.Skip(1).Any(char.IsUpper) ? plant : char.ToLower(plant[0], Here) + plant[1..];
}
