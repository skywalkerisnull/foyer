using Mise.Server.Plans;
using System.Security.Claims;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;

namespace Mise.Server.Web;

/// <summary>What Mise puts in Foyer's shell besides its card: the numbers on its tabs, and what search finds.</summary>
internal static class ShellParts
{
    public static void MapShellParts(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/_parts/to-buy", async (MiseApiClient api, TimeProvider clock, IZones zones, CancellationToken ct) =>
        {
            var list = await api.GetShoppingListAsync(Weeks.ToText(Weeks.Today(clock, zones)), ct);
            return Badge(list.Items.Count(ShoppingCheckText.IsToBuy), "to buy");
        });

        // One that has run out matters more than those still counting.
        routes.MapGet("/_parts/timers", async (MiseApiClient api, TimeProvider clock, IZones zones, CancellationToken ct) =>
        {
            var timers = KitchenTimersModel.From(await api.ListKitchenTimersAsync(ct), clock.GetUtcNow(), zones.Home);
            var running = timers.Counting.Count(t => timers.StateOf(t) == KitchenTimerState.Running);
            return timers.Alarms.Count is > 0 and var done ? Badge(done, done == 1 ? "timer done" : "timers done", "now") : Badge(running, running == 1 ? "timer running" : "timers running");
        });
    }

    private static IResult Badge(int n, string of, string? kind = null) =>
        Results.Content(n > 0 ? $"<b{(kind is null ? "" : $" class=\"{kind}\"")}>{n}<span class=\"unseen\"> {of}</span></b>" : "", "text/html");
}

/// <summary>The planned meals, on Foyer's calendar. A meal's dishes are part of it, and what's only suggested isn't on yet.</summary>
internal sealed class MealDates(MiseApiClient api, WeekRule rule, IZones zones) : IDates
{
    public string Module => MiseModule.Id;

    [Rpc("GetWeek")]
    public async Task<IReadOnlyList<DatedItem>> GetAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct)
    {
        var starts = new List<DateOnly>();
        for (var week = Weeks.StartOf(first, rule.Starts); week <= last; week = week.AddDays(7)) starts.Add(week);
        var weeks = await Task.WhenAll(starts.Select(w => api.GetWeekAsync(Weeks.ToText(w), ct)));
        // What's done ahead for one, on its own day (ADR-0011).
        var ahead = weeks.SelectMany(w => w.EarlyParts.Select(p => (w.WeekStart, Part: p, Day: Weeks.TryParse(p.Date, out var day) ? day : default))).Where(p => p.Day >= first && p.Day <= last)
            .Select(p => new DatedItem(p.Day, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(p.Part.StartTime.ToDateTimeOffset(), zones.Home).DateTime), p.Part.Title, "Ahead of time", $"/mise/plan/{p.WeekStart}/day/{p.Part.Date}"));
        // What's cooked ahead for days to come (ADR-0019): on the day it's cooked, as well as the days it's eaten.
        var preps = weeks.SelectMany(w => w.Preps.Select(p => (w.WeekStart, Prep: p, Day: Weeks.TryParse(p.Date, out var day) ? day : default))).Where(p => p.Day >= first && p.Day <= last)
            .Select(p => new DatedItem(p.Day, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(p.Prep.StartTime.ToDateTimeOffset(), zones.Home).DateTime), $"Meal prep: {p.Prep.Title}", "Meal prep", $"/mise/plan/{p.WeekStart}/day/{p.Prep.Date}"));
        return [.. ahead, .. preps, .. weeks.SelectMany(w => w.Entries.Where(e => e.Status == MealEntryStatus.Planned && e.WithEntryId.Length == 0).Select(e => (Week: w.WeekStart, Meal: e)))
            .Select(m => (m.Week, m.Meal, Day: Weeks.TryParse(m.Meal.Date, out var day) ? day : default)).Where(m => m.Day >= first && m.Day <= last)
            .Select(m => new DatedItem(m.Day, ServeTimes.TryParse(m.Meal.ServeTime, out var at) ? at : null, MealText.Title(m.Meal), Slot(m.Meal.Slot), $"/mise/plan/{m.Week}/day/{m.Meal.Date}"))];
    }

    private static string Slot(MealSlot slot) => slot switch
    {
        MealSlot.Breakfast => "Breakfast", MealSlot.Lunch => "Lunch", MealSlot.Snacks => "Snacks", MealSlot.Supper => "Supper", _ => "Dinner",
    };
}

/// <summary>Meals and recipes, from Foyer's search: meals first, or whichever matches best, as the home likes.</summary>
internal sealed class RecipeSearch(MiseApiClient api, ISettings settings) : ISearch
{
    public string Module => MiseModule.Id;

    [Rpc("ListRecipes", "ListSavedMeals")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) 
    {
        var meals = MealSearch.Find(await api.ListSavedMealsAsync(ct), words).Take(4).Select(m => (Rank: MealSearch.Rank(m, words) ?? 9, Hit: new SearchHit(m.Name, "Meal", MealChoiceText.OpenUrl(m))));
        var recipes = (await api.ListRecipesAsync(words, ct)).Recipes.Take(8).Select(r => (Rank: MealSearch.Rank(r.Title, words) ?? 9, Hit: new SearchHit(r.Title, "Recipe", $"/mise/recipes/{Uri.EscapeDataString(r.Id)}")));
        var all = meals.Concat(recipes);
        return [.. (settings.Get(MiseSettings.MealsFirst) == "first" ? all : all.OrderBy(x => x.Rank)).Take(8).Select(x => x.Hit)];
    }
}

/// <summary>Which day weeks start on, for Foyer's settings page.</summary>
internal sealed class WeekStartKept(MiseApiClient api) : IKeepsSettings
{
    public string Module => MiseModule.Id;

    public async Task<IReadOnlyList<KeptByPart>> GetAsync(ClaimsPrincipal user, CancellationToken ct) =>
        await api.GetWeekStartAsync(ct) is var now ? [new(MiseSettings.WeekStarts.Id, now.Starts, MiseSettings.WeekStartPage, now.ChangeTime?.ToDateTimeOffset())] : [];
}
