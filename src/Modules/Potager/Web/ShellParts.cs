using System.Globalization;
using System.Security.Claims;
using Potager.Contracts.Garden.V1;
using Potager.Notifications;
using Potager.Rules;

namespace Potager.Web;

/// <summary>The garden in Foyer's search: plants, beds with what's in them, packets of seed and what's sprayed.</summary>
internal sealed class GardenSearch(PotagerClient api, IFeatures features) : ISearch
{
    public string Module => PotagerModule.Id;

    [Rpc("ListPlants", "ListBeds", "ListSeedPackets", "ListSupports", "ListSprayProducts")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct)
    {
        var (plants, beds, seeds, supports) = (api.PlantsAsync(ct), api.BedsAsync(ct), features.On(Switches.Seeds) ? api.SeedsAsync(ct: ct) : Task.FromResult<IReadOnlyList<SeedPacket>>([]), api.SupportsAsync(ct));
        bool Has(string text) => text.Contains(words, StringComparison.OrdinalIgnoreCase);
        var found = (await beds).Where(b => Has(b.Name) || b.Growing.Any(g => Has(g.PlantName)))
            .Select(b => new SearchHit(b.Name, $"{(b.AreaName.Length > 0 ? b.AreaName : "In the garden")}{(b.Growing.Count == 0 ? "" : ": ")}{string.Join(", ", b.Growing.Select(g => g.PlantName).Distinct())}", "/potager/beds/" + b.Id));
        found = found.Concat((await supports).Where(s => Has(s.Called)).Select(s => new SearchHit(s.Called, GardenText.Support(s), "/potager/supports/" + s.Id)));
        // Its page is for whoever looks after spraying.
        if (user.May(PotagerPolicies.Spray) && features.On(Switches.Spraying)) found = found.Concat((await api.SprayProductsAsync(ct)).Where(p => !p.PutAway && Has(p.Name)).Select(p => new SearchHit(p.Name, "Something you spray, " + GardenText.Withheld(p), "/potager/spray/products/" + p.Id)));
        return [.. found.Concat((await plants).Where(p => Has(p.Name)).Select(p => new SearchHit(p.Name, GardenText.Window(p) is { Length: > 0 } w ? $"Plant, {char.ToLowerInvariant(w[0])}{w[1..]}" : "Plant", "/potager/plants/" + p.Id)))
            .Concat((await seeds).Where(p => Has(p.PlantName) || Has(p.Variety)).Select(p => new SearchHit(p.Variety.Length > 0 ? p.Variety : p.PlantName, $"Seed: {p.PlantName}, {GardenText.Of(GardenText.Lefts, p.Left).ToLowerInvariant()}{(p.Left == SeedLeft.Some ? " left" : "")}", "/potager/seeds/" + p.Id))).Take(8)];
    }
}

/// <summary>
/// What's expected to be ready, on the calendar, on the first day of it, the day a spray's days before picking are over, and the last day to sow what's on the family's list and isn't in. Watering and the like come round too often to be there, and stay
/// on the garden's own list.
/// </summary>
internal sealed class GardenDates(PotagerClient api) : IDates
{
    public string Module => PotagerModule.Id;

    [Rpc("ListPlantings", "GetPlantingGuide", "ListSprays")]
    public async Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct)
    {
        var sprayed = (await api.SpraysAsync(ct: ct)).NoPicking;
        // Whether a spray is still in the way on the day it's expected.
        bool Held(Planting p) => sprayed.Any(h => h.PlantingId == p.Id && (h.AskProductId.Length > 0 || string.CompareOrdinal(h.Until, p.ReadyOn) > 0));
        return
        [
            // Two rows of the same thing in one bed are one thing to look at.
            .. (await api.PlantingsAsync(growing: true, Iso(first), Iso(last), ct: ct)).GroupBy(p => (p.ReadyOn, p.PlantId, p.BedId, Held(p))).Select(g => g.First())
                .Select(p => new DatedItem(DateOnly.ParseExact(p.ReadyOn, "yyyy-MM-dd", CultureInfo.InvariantCulture), null, Held(p) ? $"{p.PlantName}: not to be picked yet" : $"{p.PlantName} ready", p.NoPicking.Length > 0 ? $"{GardenText.In(p)}. {p.NoPicking}" : GardenText.In(p), "/potager/plantings/" + p.Id)),
            // Only once every day that was asked for is known.
            .. sprayed.Where(h => h.AskProductId.Length == 0 && string.CompareOrdinal(h.Until, Iso(first)) >= 0 && string.CompareOrdinal(h.Until, Iso(last)) <= 0)
                .Select(h => new DatedItem(DateOnly.ParseExact(h.Until, "yyyy-MM-dd", CultureInfo.InvariantCulture), null, "The label's days are over", h.Name, h.PlantingId.Length > 0 ? "/potager/plantings/" + h.PlantingId : "/potager/beds/" + h.BedId)),
            .. (await api.GuideAsync(ct: ct)).Advice.Where(p => p.Plant.Chosen).SelectMany(p => LastDays(p, first, last)),
        ];
    }

    /// <summary>The end of its months, each time they come round. Not of the run it's already in for.</summary>
    internal static IEnumerable<DatedItem> LastDays(PlantNow p, DateOnly first, DateOnly last)
    {
        if (SowingWindow.Of(p.Plant.SowFrom, p.Plant.SowTo) is not { AllYear: false } window) yield break;
        for (var year = first.Year; year <= last.Year; year++)
        {
            DateOnly day = new(year, window.To, DateTime.DaysInMonth(year, window.To));
            if (day < first || day > last || (p.Started && Iso(day) == p.Until)) continue;
            yield return new(day, null, $"Last day for {JobRules.Name(p.Plant.Name)}", "To sow or plant", "/potager/plants/" + p.Plant.Id);
        }
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>What won't wait: a frost tonight, wicking boxes to fill, something ready to pick, or the last weeks to sow something on the family's list. Only what this person may do something about.</summary>
internal sealed class GardenAttention(PotagerClient api, GardenClock clock) : IAttention
{
    public string Module => PotagerModule.Id;

    [Rpc("ListJobs")]
    public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var all = await api.JobsAsync(ct);
        var jobs = all.Jobs;
        List<Job> fills = user.May(PotagerPolicies.Jobs) ? [.. jobs.Where(j => j.Kind == JobKind.Fill)] : [];
        return
        [
            .. all.Frost is { } frost && user.May(PotagerPolicies.Jobs) ? (AttentionItem[])[new(frost.Title, frost.Detail, "/potager/garden", "Cover", frost.Night, FrostNotices.About)] : [],
            .. all.Wind.Length > 0 && user.May(PotagerPolicies.Jobs) ? (AttentionItem[])[new("Strong wind on the way", all.Wind, "/potager/garden", "Look", Iso(clock.Today), "wind")] : [],
            .. fills.Count > 0 ? (AttentionItem[])[Fill(fills, GardenClock.At(clock.Today, TimeOnly.MinValue, clock.Zone))] : [],
            .. from j in jobs
               where j.Kind == JobKind.FirstFill && user.May(PotagerPolicies.Jobs)
               select new AttentionItem(j.Title, j.Detail, "/potager/jobs", "Say", j.AboutId, "boxes-new"),
            .. from j in jobs
               where j.Pressing && j.Kind != JobKind.Fill && user.May(j.Kind == JobKind.Harvest ? PotagerPolicies.Harvests : PotagerPolicies.Plan)
               select new AttentionItem(j.Title, j.Detail, Do(j), j.CheckLabel ? "Look" : j.Kind == JobKind.Harvest ? "Pick" : "Plant", Occasion(j, clock.Today), j.Kind == JobKind.Harvest ? ReadyNotices.About(j.AboutId) : null),
        ];
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>One line for all of them, as they're told of: it's one trip with the hose.</summary>
    /// <param name="today">When today began, for one low since the last look.</param>
    internal static AttentionItem Fill(IReadOnlyList<Job> jobs, DateTimeOffset today)
    {
        static DateTimeOffset? At(string at) => at.Length == 0 ? null : DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        List<string> Names(IEnumerable<Job> of) => [.. of.Select(j => j.Title[JobRules.Fills.Length..])];
        var (names, empty) = (Names(jobs), Names(jobs.Where(j => j.Pressing)));
        return new(FillNotices.Title(names),
            jobs.Count == 1 ? jobs[0].Detail : empty.Count > 0 ? $"{JobRules.List(empty)} {(empty.Count == 1 ? "is" : "are")} probably empty, by our estimate" : $"{JobRules.List(names)}, by our estimate",
            jobs.Count == 1 ? Do(jobs[0]) : "/potager/jobs", "Fill", FillNotices.Occasion(jobs.Select(j => (At(j.SeenFrom) ?? today, At(j.WorseFrom)))), FillNotices.About);
    }

    /// <summary>What's ready is worse left. What's to sow is only here in its last weeks: it's late already.</summary>
    internal static string Occasion(Job job, DateOnly today) =>
        job.Kind == JobKind.Harvest ? AttentionItem.When(DateOnly.ParseExact(job.DueFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture), today) : job.DueFrom;

    /// <summary>Where a job is done.</summary>
    public static string Do(Job job) => job.Kind switch
    {
        JobKind.Harvest => "/potager/harvests/new?planting=" + job.AboutId,
        JobKind.Sow => "/potager/plantings/new?plant=" + job.AboutId,
        JobKind.Fill => "/potager/beds/" + job.AboutId,
        _ => "/potager/jobs",
    };
}
