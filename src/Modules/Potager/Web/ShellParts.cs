using System.Globalization;
using System.Security.Claims;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.Web;

/// <summary>The garden in Foyer's search: plants, and beds with what's in them.</summary>
internal sealed class GardenSearch(PotagerClient api) : ISearch
{
    public string Module => PotagerModule.Id;

    [Rpc("ListPlants", "ListBeds")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct)
    {
        var (plants, beds) = (api.PlantsAsync(ct), api.BedsAsync(ct));
        bool Has(string text) => text.Contains(words, StringComparison.OrdinalIgnoreCase);
        var found = (await beds).Where(b => Has(b.Name) || b.Growing.Any(g => Has(g.PlantName)))
            .Select(b => new SearchHit(b.Name, b.Growing.Count == 0 ? "In the garden" : $"In the garden: {string.Join(", ", b.Growing.Select(g => g.PlantName).Distinct())}", "/potager/garden#bed-" + b.Id));
        return [.. found.Concat((await plants).Where(p => Has(p.Name)).Select(p => new SearchHit(p.Name, GardenText.Window(p) is { Length: > 0 } w ? $"Plant, {char.ToLowerInvariant(w[0])}{w[1..]}" : "Plant", "/potager/plants/" + p.Id))).Take(8)];
    }
}

/// <summary>
/// What's expected to be ready, on the calendar, on the first day of it. Watering and the like come round too often to be there, and stay
/// on the garden's own list.
/// </summary>
internal sealed class GardenDates(PotagerClient api) : IDates
{
    public string Module => PotagerModule.Id;

    [Rpc("ListPlantings")]
    public async Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct) =>
    [
        // Two rows of the same thing in one bed are one thing to look at.
        .. (await api.PlantingsAsync(growing: true, Iso(first), Iso(last), ct)).GroupBy(p => (p.ReadyOn, p.PlantId, p.BedId)).Select(g => g.First())
            .Select(p => new DatedItem(DateOnly.ParseExact(p.ReadyOn, "yyyy-MM-dd", CultureInfo.InvariantCulture), null, $"{p.PlantName} ready", p.BedName, "/potager/plantings/" + p.Id)),
    ];

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>What won't wait: something ready to pick, or the last weeks to sow something on the family's list. Only what this person may do something about.</summary>
internal sealed class GardenAttention(PotagerClient api, GardenClock clock) : IAttention
{
    public string Module => PotagerModule.Id;

    [Rpc("ListJobs")]
    public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
    [
        .. from j in (await api.JobsAsync(ct)).Jobs
           where j.Pressing && user.May(j.Kind == JobKind.Harvest ? PotagerPolicies.Harvests : PotagerPolicies.Plan)
           select new AttentionItem(j.Title, j.Detail, Do(j), j.Kind == JobKind.Harvest ? "Pick" : "Plant", Occasion(j, clock.Today), j.Kind == JobKind.Harvest ? Notifications.ReadyNotices.About(j.AboutId) : null),
    ];

    /// <summary>What's ready is worse left. What's to sow is only here in its last weeks: it's late already.</summary>
    internal static string Occasion(Job job, DateOnly today) =>
        job.Kind == JobKind.Harvest ? AttentionItem.When(DateOnly.ParseExact(job.DueFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture), today) : job.DueFrom;

    /// <summary>Where a job is done.</summary>
    public static string Do(Job job) => job.Kind switch
    {
        JobKind.Harvest => "/potager/harvests/new?planting=" + job.AboutId,
        JobKind.Sow => "/potager/plantings/new?plant=" + job.AboutId,
        _ => "/potager/jobs",
    };
}
