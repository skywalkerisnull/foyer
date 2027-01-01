using System.Security.Claims;
using Foyer;

namespace Potager.Web;

/// <summary>What Potager would like settled while Foyer is being set up (Foyer's ADR-0026). Its climate comes from where home is, which Foyer has asked already.</summary>
internal sealed class GardenSetup(PotagerClient api) : ISetup
{
    public string Module => PotagerModule.Id;

    public async Task<IReadOnlyList<SetupStep>> GetAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!user.May(PotagerPolicies.Plan)) return [];
        var garden = await api.GardenAsync(ct);
        return Steps([.. garden.Areas.Select(a => a.Name)], garden.Beds.Count);
    }

    /// <summary>The steps, from what's there. Pure.</summary>
    public static IReadOnlyList<SetupStep> Steps(IReadOnlyList<string> areas, int beds) =>
    [
        new("potager.beds", "Your first bed", beds == 0 ? "What you grow is kept by the bed, box or pot it’s in" : beds == 1 ? "1 is here" : $"{beds} are here", "/potager/beds/new", beds > 0),
        new("potager.map", "Draw the garden", areas.Count == 0 ? "A map of where the beds are, and what shades them" : string.Join(", ", areas), "/potager/garden/setup", areas.Count > 0, IfYouLike: true, Feature: Switches.Map),
    ];
}
