using Microsoft.AspNetCore.Http.HttpResults;
using Prospera.Contracts.V1;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.Server.Web;

/// <summary>What js asks for after a page: how many things need a look, and what the forecast warns of once it is worked out.</summary>
internal static class AttentionEndpoints
{
    public const string Page = "/prospera/attention";
    public const string Count = "/prospera/attention/count";
    public const string Forecast = "/prospera/attention/forecast";

    public static void MapAttention(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProsperaAddress.Within(Count), async (Attention attention, CancellationToken ct) => new RazorComponentResult<AttentionCount>(new { Count = (await attention.ListAsync(ct)).Count }));
        app.MapGet(ProsperaAddress.Within(Forecast), async (ProsperaApiClient api, CancellationToken ct) => new RazorComponentResult<AttentionForecast>(new { Items = await WarningsAsync(api, ct) }));
    }

    /// <summary>What the household's forecast warns of and can still be changed. With <see cref="ProsperaApiClient.OnlyRemembered"/> it doesn't wait.</summary>
    public static async Task<IReadOnlyList<AttentionItem>> WarningsAsync(ProsperaApiClient api, CancellationToken ct)
    {
        try
        {
            var run = await api.RunForecastAsync(new(), ct);
            return [.. run.Warnings.GroupBy(w => (w.Kind, About: w.Kind == ForecastWarningKind.Shortfall ? w.AccountId : w.Label))
                .Select(g => Components.Forecast.WorthALook.Say(g.First(), ofPerson: false, capConfirmed: true, run.Gaps)).Where(w => w.Urgent)
                .Select(w => new AttentionItem(AttentionAbout.Plan, false, "plan", w.Title, w.More, "/prospera/forecast#look", "See it"))];
        }
        catch (ApiPreconditionException)
        {
            return []; // there is nothing to forecast from yet
        }
    }
}
