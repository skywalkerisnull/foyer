using System.Security.Claims;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>Feeding's part of "Needs a look", for each child: vitamin D is once a day, and easy to forget. And details that couldn't be brought here.</summary>
internal sealed class FeedingAttention(FeedingClient api, Uses uses, Household home) : IAttention
{
    public string Module => "feeding";

    [Rpc("ListBabies", "GetToday")]
    public async Task<IReadOnlyList<AttentionItem>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        List<AttentionItem> items = [];
        foreach (var (baby, name, address) in await EachChild.OfAsync(api))
        {
            using var whose = api.Only(baby);
            if (baby.DetailsLost && user.May(FeedingPolicies.Baby)) items.Add(new($"The details {(name.Length > 0 ? $"of {name} " : "")}couldn't be brought here", "Enter the date of birth: ages, the formula guide and the growth curves need it", "/feeding/baby" + address, "Enter them"));
            // Only for someone who can tick it, and with a way to: on a feed, or as a medicine.
            var on = uses.Of(baby);
            if (user.May(FeedingPolicies.Log) && on[Switches.VitaminD] && on.Any(Switches.Feeds, Switches.Medicines) && !(await api.TodayAsync(home.Zone.Id, ct)).VitaminD) items.Add(new($"Vitamin D{(name.Length > 0 ? $" for {name}" : "")}, not given yet", on[Switches.Feeds] ? "Tick it when you log a feed" : "Give it as a medicine", (on[Switches.Feeds] ? "/feeding/log/feed" : "/feeding/vitamin-d") + address, on[Switches.Feeds] ? "Log a feed" : "Vitamin D", $"{home.Today:yyyy-MM-dd}"));
        }

        return items;
    }
}

/// <summary>Feeding's part of search. Medicines, events, foods and meals.</summary>
internal sealed class FeedingSearch(FeedingClient api, Uses uses, Household home) : ISearch
{
    public string Module => "feeding";

    [Rpc("ListBabies", "ListMedicines", "ListEvents", "ListFoods", "ListMeals")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct)
    {
        List<SearchHit> hits = [];
        foreach (var (baby, name, address) in await EachChild.OfAsync(api))
        {
            using var whose = api.Only(baby);
            var on = uses.Of(baby);
            // When a medicine was last given and which foods were reacted to are one child's, so with several each says whose.
            hits.AddRange(((IEnumerable<SearchHit>)[.. on[Switches.Medicines] ? await MedicinesAsync(words, user, ct) : [], .. on[Switches.Events] ? await EventsAsync(words, user, ct) : [], .. on[Switches.Solids] ? await FoodsAsync(words, user, ct) : []]).Select(h => name.Length == 0 ? h : h with
            {
                Detail = $"{name}: {h.Detail}", Path = h.Path.Contains('?', StringComparison.Ordinal) ? h.Path + "&" + address[1..] : h.Path + address,
            }));
        }

        return hits;
    }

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
            : !m.ForBaby.Said ? new SearchHit(m.Name, "Medicine, nobody has said they have it", "/feeding/medicines")
            : new SearchHit(m.Name, "Medicine, no longer given", $"/feeding/timeline?view=list&kind={(int)EntryKind.Dose}"));
}

/// <summary>
/// Who Feeding's features can also be turned off for, and some of its settings be another value for, in Foyer's settings. With one child there's nobody to tell them from, and each switch would be there twice: so none, unless something was
/// turned off or set for them while there were others, which would otherwise hold with nothing to say so.
/// </summary>
internal sealed class FeedingChildren(FeedingClient api, IFeatures features, Ways ways) : IFeatureSubjects
{
    public string Module => FeedingModule.Id;
    public string Noun => "child";

    [Rpc("ListBabies")]
    public async Task<IReadOnlyList<FeatureSubject>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var all = await api.BabiesAsync();
        return all is [var only] && !Differs(features, only.Id) && !ways.Differ(only.Id) ? [] : [.. all.Select(b => new FeatureSubject(IdOf(b.Id), Words.Name(all, b)))];
    }

    public static string IdOf(int baby) => baby.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Whether anything the household has on is off for this child.</summary>
    public static bool Differs(IFeatures features, int baby) => Switches.All.Any(f => f.ForEach && features.On(f.Id) && !features.On(f.Id, IdOf(baby)));
}

/// <summary>For what's asked of no page, and so is about every child that isn't put away. With one, neither a name nor an address says so.</summary>
internal static class EachChild
{
    public static async Task<IReadOnlyList<(Baby Baby, string Name, string Address)>> OfAsync(FeedingClient api)
    {
        var (all, shown) = (await api.BabiesAsync(), (await api.BabiesAsync()).Where(b => !b.PutAway).ToList());
        return [.. shown.Select(b => shown.Count == 1 ? (b, "", "") : (b, Words.Name(all, b), $"?{CurrentBaby.Field}={b.Id}"))];
    }
}
