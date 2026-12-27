using System.Security.Claims;
using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>Feeding's part of "Needs a look": vitamin D is once a day, and easy to forget.</summary>
internal sealed class FeedingAttention(FeedingClient api, Household home) : IAttention
{
    public string Module => "feeding";

    public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        (await api.TodayAsync(home.Zone.Id, ct)).VitaminD ? [] : [new("Vitamin D, not given yet", "Tick it when you log a feed", "/feeding/log/feed", "Log a feed")];
}

/// <summary>Feeding's part of search. Medicines, events, foods and meals.</summary>
internal sealed class FeedingSearch(FeedingClient api, Household home) : ISearch
{
    public string Module => "feeding";

    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        [.. await MedicinesAsync(words, ct), .. await EventsAsync(words, ct), .. await FoodsAsync(words, ct)];

    private async Task<IEnumerable<SearchHit>> FoodsAsync(string words, CancellationToken ct) => words.Trim() is not { Length: > 0 } wanted ? [] :
    [
        .. (await api.FoodsAsync(home.Zone.Id, ct)).Where(f => f.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).Select(f => new SearchHit(f.Name, f.State == FoodState.Reacted ? "Food, reaction recorded" : "Food", $"/feeding/foods/{f.Id}")),
        .. (await api.MealsAsync(ct)).Where(m => m.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).Select(m => new SearchHit(m.Name, "Meal", $"/feeding/meals/{m.Id}")),
    ];

    private async Task<IEnumerable<SearchHit>> EventsAsync(string words, CancellationToken ct) =>
        words.Trim().Length == 0 ? [] : (await api.EventsAsync(words, ct)).Select(e => new SearchHit(e.Title, $"Event, {home.When(e.Time)}", $"/feeding/timeline/event/{e.Id}"));

    private async Task<IEnumerable<SearchHit>> MedicinesAsync(string words, CancellationToken ct) =>
        (await api.MedicinesAsync(ct)).Where(m => m.Name.Contains(words.Trim(), StringComparison.CurrentCultureIgnoreCase)).Select(m => m.Active
            ? new SearchHit(m.Name, m.Status.LastDoseTime is { } last ? $"Medicine, last given {home.When(last)}" : "Medicine, never given", $"/feeding/log/dose?medicine={m.Id}")
            : new SearchHit(m.Name, "Medicine, no longer given", $"/feeding/timeline?view=list&kind={(int)EntryKind.Dose}"));
}
