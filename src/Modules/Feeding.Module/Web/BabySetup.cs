using System.Security.Claims;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Services;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>What Feeding would like settled while Foyer is being set up (Foyer's ADR-0026). Medicines are never offered here: which there are, and how often, is from the label or a doctor.</summary>
internal sealed class BabySetup(FeedingClient api) : ISetup
{
    public string Module => "feeding";

    public async Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var shown = await EachChild.OfAsync(api);
        if (shown.Count == 0) return [];
        // Only a name is asked of this list, and there's one for every child.
        var foods = user.May(FeedingPolicies.Food) ? (await api.FirstFoodsAsync(ct)).Count(f => f.Here.Length > 0) : 0;
        return [.. Steps([.. shown.Select(c => (c.Name.Length > 0 ? c.Name : c.Baby.Name, c.Baby.BirthDate.Length > 0, c.Address))], foods).Where(s => user.May(s.Id == Foods ? FeedingPolicies.Food : FeedingPolicies.Baby))];
    }

    private const string Foods = "feeding.first_foods";

    /// <summary>The steps, from what's there. Pure.</summary>
    public static IReadOnlyList<SetupStep> Steps(IReadOnlyList<(string Name, bool Born, string Address)> children, int foods)
    {
        var without = children.Where(c => !c.Born).ToList();
        var ask = without.Count > 0 ? without[0] : children[0];
        return
        [
            new("feeding.baby", "Name and date of birth", without.Count == 0 ? string.Join(", ", children.Select(c => c.Name).Where(n => n.Length > 0)) : without.Count > 1 || children.Count > 1 ? $"{string.Join(", ", without.Select(c => c.Name))}: no date of birth yet" : "Ages, growth and how much formula go by it",
                "/feeding/baby" + ask.Address, without.Count == 0),
            new("feeding.what", "What you’ll keep track of", "Feeds, nappies, sleep and the rest. What’s turned off isn’t shown", "/feeding/baby" + children[0].Address, IfYouLike: true, BySaying: true),
            new(Foods, "First foods to start with", foods == 0 ? $"{FirstFoods.All.Count} plain foods and common allergens to choose from. No medicines" : $"{foods} are on your list", "/feeding/foods/first?setup=true", foods > 0, IfYouLike: true, Feature: Switches.Solids),
        ];
    }
}
