using System.Security.Claims;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>Feeding's part of "Needs a look": vitamin D is once a day, and easy to forget.</summary>
internal sealed class FeedingAttention(FeedingClient api, Household home) : IAttention
{
    public string Module => "feeding";

    [Rpc("GetToday")]
    public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        // Only for someone who can tick it.
        !user.May(FeedingPolicies.Log) || (await api.TodayAsync(home.Zone.Id, ct)).VitaminD ? [] : [new("Vitamin D, not given yet", "Tick it when you log a feed", "/feeding/log/feed", "Log a feed", $"{home.Today:yyyy-MM-dd}")];
}

/// <summary>Feeding's part of search. Medicines, events, foods and meals.</summary>
internal sealed class FeedingSearch(FeedingClient api, Household home) : ISearch
{
    public string Module => "feeding";

    [Rpc("ListMedicines", "ListEvents", "ListFoods", "ListMeals")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        [.. await MedicinesAsync(words, user, ct), .. await EventsAsync(words, user, ct), .. await FoodsAsync(words, user, ct)];

    private async Task<IEnumerable<SearchHit>> FoodsAsync(string words, ClaimsPrincipal user, CancellationToken ct) => words.Trim() is not { Length: > 0 } wanted ? [] :
    [
        .. (await api.FoodsAsync(home.Zone.Id, ct)).Where(f => f.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).Select(f => new SearchHit(f.Name, f.State == FoodState.Reacted ? "Food, reaction recorded" : f.NamedReacted ? "Food, named like something reacted to" : f.WithinReacted ? "Food, could be what a reaction was to" : "Food", $"/feeding/foods/{f.Id}")),
        .. (await api.MealsAsync(ct)).Where(m => m.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase)).Select(m => new SearchHit(m.Name, m.Reacted ? "Meal, reaction recorded" : m.NamedReacted ? "Meal, named like something reacted to" : m.WithinReacted ? "Meal, could be what a reaction was to" : "Meal", user.May(FeedingPolicies.Food) ? $"/feeding/meals/{m.Id}" : "/feeding/foods")),
    ];

    private async Task<IEnumerable<SearchHit>> EventsAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        words.Trim().Length == 0 ? [] : (await api.EventsAsync(words, ct)).Select(e => new SearchHit(e.Title, $"Event, {home.When(e.Time)}", user.May(FeedingPolicies.Log) ? $"/feeding/timeline/event/{e.Id}" : $"/feeding/timeline?day={home.Local(e.Time):yyyy-MM-dd}&view=list"));

    private async Task<IEnumerable<SearchHit>> MedicinesAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        (await api.MedicinesAsync(ct)).Where(m => m.Name.Contains(words.Trim(), StringComparison.CurrentCultureIgnoreCase)).Select(m => m.Active
            ? new SearchHit(m.Name, m.Status.LastDoseTime is { } last ? $"Medicine, last given {home.When(last)}" : "Medicine, never given", user.May(FeedingPolicies.Log) ? $"/feeding/log/dose?medicine={m.Id}" : "/feeding/medicines")
            : new SearchHit(m.Name, "Medicine, no longer given", $"/feeding/timeline?view=list&kind={(int)EntryKind.Dose}"));
}
