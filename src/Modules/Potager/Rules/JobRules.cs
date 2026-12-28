using System.Globalization;

namespace Potager.Rules;

/// <summary>Kept in the database: only ever added to.</summary>
public enum JobSort : short { Water = 1, Feed = 2, Sow = 3, Harvest = 4 }

/// <summary>The same job has the same key each time it comes round: "water-018f…".</summary>
public readonly record struct JobKey(JobSort Sort, Guid About)
{
    public override string ToString() => $"{Sort.ToString().ToLowerInvariant()}-{About}";

    public static JobKey? Parse(string text) =>
        text.Split('-', 2) is [var sort, var about] && Guid.TryParse(about, out var id) && Enum.GetValues<JobSort>().Where(s => s.ToString().Equals(sort, StringComparison.OrdinalIgnoreCase)).ToList() is [var found]
            ? new(found, id) : null;
}

/// <param name="Growing">The names of what's in it.</param>
/// <param name="Area">Which area it's in, when there's more than one.</param>
/// <param name="Since">When there was first something to look after: its oldest planting, or the day a tree was added. Null when there's nothing.</param>
public sealed record BedToTend(Guid Id, string Name, IReadOnlyList<string> Growing, int? WaterEveryDays, int? FeedEveryWeeks, DateOnly? Since, string Area = "");

/// <param name="Whole">It goes in as a seedling, a clove or a cutting rather than as seed.</param>
/// <param name="LastStarted">The latest any of it went in.</param>
public sealed record PlantToSow(Guid Id, string Name, bool Whole, SowingWindow? Window, DateOnly? LastStarted);

public sealed record PlantToPick(Guid PlantingId, string Name, string? Bed, DateOnly? ReadyOn, DateOnly? LastPicked, string Area = "");

/// <param name="From">The first day of this time round. It stays while the job waits, and is another when it comes round again.</param>
public sealed record DueJob(JobKey Key, string Title, string Detail, bool Pressing, DateOnly From);

/// <summary>
/// What there is to do today, worked out from the garden each time it's asked for. Nothing is stored but the ticks, so a job can't be left over
/// from something that has changed.
/// </summary>
public static class JobRules
{
    private static readonly CultureInfo Here = CultureInfo.GetCultureInfo("en-AU");

    /// <param name="ticked">The last day each job was ticked off.</param>
    public static IReadOnlyList<DueJob> Due(IEnumerable<BedToTend> beds, IEnumerable<PlantToSow> plants, IEnumerable<PlantToPick> plantings, IReadOnlyDictionary<JobKey, DateOnly> ticked, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(ticked);
        DateOnly? Last(JobKey key) => ticked.TryGetValue(key, out var on) ? on : null;
        var jobs = plantings.Select(p => Pick(p, Last(new(JobSort.Harvest, p.PlantingId)), today))
            .Concat(plants.Select(p => Sow(p, Last(new(JobSort.Sow, p.Id)), today)))
            .Concat(beds.SelectMany(b => (DueJob?[])
            [
                Tend(b, JobSort.Water, "Water", b.WaterEveryDays, b.WaterEveryDays, "day", Last(new(JobSort.Water, b.Id)), today),
                Tend(b, JobSort.Feed, "Feed", b.FeedEveryWeeks * 7, b.FeedEveryWeeks, "week", Last(new(JobSort.Feed, b.Id)), today),
            ]));
        return [.. jobs.OfType<DueJob>().OrderByDescending(j => j.Pressing)];
    }

    private static DueJob? Pick(PlantToPick p, DateOnly? ticked, DateOnly today)
    {
        if (p.ReadyOn is not { } ready || today < ready.AddDays(-PlantingRules.Soon)) return null;
        var key = new JobKey(JobSort.Harvest, p.PlantingId);
        var last = p.LastPicked is { } picked && (ticked is null || picked > ticked) ? picked : ticked;
        var where = p.Bed is null ? "" : $"{In(p.Bed, p.Area)}. ";
        if (today < ready)
        {
            // Looked at already, or picked early.
            return last >= ready.AddDays(-PlantingRules.Soon) ? null : new(key, $"{Name(p.Name, true)}: nearly ready", $"{where}From {Day(ready, today)}", false, ready);
        }

        // A look before it was ready doesn't count now that it is.
        if (last >= ready && today < last.Value.AddDays(PlantingRules.PickAgainAfter)) return null;
        return new(key, $"Pick {Name(p.Name)}", where + (last >= ready ? $"Last picked {Day(last.Value, today)}" : ready == today ? "Ready from today" : $"Ready since {Day(ready, today)}"), true, last >= ready ? last.Value.AddDays(PlantingRules.PickAgainAfter) : ready);
    }

    private static DueJob? Sow(PlantToSow p, DateOnly? ticked, DateOnly today)
    {
        // What can go in all year has no time it must.
        if (p.Window is not { } window || window.Around(today) is not { } open || p.LastStarted >= open.First || ticked >= open.First) return null;
        var pressing = window.IsLastWeeks(today);
        return new(new(JobSort.Sow, p.Id), SowTitle(p.Name, p.Whole), $"{(pressing ? "Last weeks: until" : "Until")} {Day(open.Last, today)}", pressing, open.First);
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

    /// <summary>In a sentence: "tomatoes" and "snow peas". A name with another capital in it is left as it is: "Thai Basil".</summary>
    public static string Name(string plant, bool first = false) => first || plant.Length < 2 || plant.Skip(1).Any(char.IsUpper) ? plant : char.ToLower(plant[0], Here) + plant[1..];
}
