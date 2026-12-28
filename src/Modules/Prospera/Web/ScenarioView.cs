using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>A what-if with what it comes to and what its forms are filled in from: for its page, and for the panels of its changes.</summary>
/// <param name="Outcome">Null when there is no forecast; then so are the others, and <paramref name="Refused"/> says why.</param>
internal sealed record ScenarioView(Scenario Scenario, HouseholdNames Names, ScenarioOutcome? Outcome, ScenarioHousehold? Home, ScenarioText? Text, string? Refused)
{
    /// <summary>What a change does, and when, in words.</summary>
    public (string What, string When) Of(ScenarioChange change) => Text?.Of(change) ?? (change.Summary, "");

    /// <exception cref="ApiNotReadyException">Its figures aren't remembered, and the client asks only for those that are.</exception>
    public static async Task<ScenarioView> LoadAsync(ProsperaApiClient api, HouseholdClock clock, Scenario scenario, HouseholdNames names, int years, CancellationToken ct)
    {
        try
        {
            var outcome = (await ScenarioComparison.RunAsync(api, years, [[scenario.Id]], ct)).Results[0];
            var home = await ScenarioHousehold.LoadAsync(api, names, clock.Today(), outcome.Plan.Forecast, scenario, outcome.Result.Forecast, ct);
            return new(scenario, names, outcome, home, new(home), null);
        }
        catch (ApiPreconditionException e)
        {
            return new(scenario, names, null, null, null, e.Message);
        }
    }

    public static async Task<ScenarioView> LoadAsync(ProsperaApiClient api, HouseholdClock clock, Guid id, string? years, HomeChoices choices, CancellationToken ct)
    {
        var names = HouseholdNames.LoadAsync(api, ct);
        var scenario = await api.GetScenarioAsync(id.ToString(), ct);
        return await LoadAsync(api, clock, scenario, await names, ScenarioForms.PeriodOf(years, choices), ct);
    }
}
