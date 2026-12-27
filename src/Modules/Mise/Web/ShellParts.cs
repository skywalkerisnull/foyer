using Mise.Server.Plans;
using System.Security.Claims;
using Mise.Contracts.Cooking.V1;

namespace Mise.Server.Web;

/// <summary>What Mise puts in Foyer's shell besides its card: the numbers on its tabs, and what search finds.</summary>
internal static class ShellParts
{
    public static void MapShellParts(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/_parts/to-buy", async (MiseApiClient api, TimeProvider clock, IConfiguration configuration, CancellationToken ct) =>
        {
            var list = await api.GetShoppingListAsync(Weeks.ToText(Weeks.StartOf(Weeks.Today(clock, configuration))), ct);
            return Badge(list.Items.Count(i => !i.Checked), "to buy");
        });

        // One that has run out matters more than those still counting.
        routes.MapGet("/_parts/timers", async (MiseApiClient api, TimeProvider clock, IConfiguration configuration, CancellationToken ct) =>
        {
            var timers = KitchenTimersModel.From(await api.ListKitchenTimersAsync(ct), clock.GetUtcNow(), Weeks.Zone(configuration));
            var running = timers.Counting.Count(t => timers.StateOf(t) == KitchenTimerState.Running);
            return timers.Alarms.Count is > 0 and var done ? Badge(done, done == 1 ? "timer done" : "timers done", "now") : Badge(running, running == 1 ? "timer running" : "timers running");
        });
    }

    private static IResult Badge(int n, string of, string? kind = null) =>
        Results.Content(n > 0 ? $"<b{(kind is null ? "" : $" class=\"{kind}\"")}>{n}<span class=\"unseen\"> {of}</span></b>" : "", "text/html");
}

/// <summary>Recipes, from Foyer's search.</summary>
internal sealed class RecipeSearch(MiseApiClient api) : ISearch
{
    public string Module => MiseModule.Id;

    [Rpc("ListRecipes")]
    public async Task<IReadOnlyList<SearchHit>> FindAsync(string words, ClaimsPrincipal user, CancellationToken ct) =>
        [.. (await api.ListRecipesAsync(words, ct)).Recipes.Take(8).Select(r => new SearchHit(r.Title, "Recipe", $"/mise/recipes/{Uri.EscapeDataString(r.Id)}"))];
}
