using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>When an account is a loan's offset, from that account's page. Each changes the loan's terms, and nothing else in them.</summary>
internal static class OffsetForms
{
    private const string AccountPage = "/prospera/accounts/{id:guid}";

    public static void MapOffsetForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/accounts/{id:guid}/offset/add", AccountPage, async (HttpContext context, Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            // The loan is chosen with the version of its terms that the page was made from.
            var chosen = context.Request.Form["loan"].ToString().Split(':');
            if (chosen.Length != 2 || !Guid.TryParse(chosen[0], out var loan) || !uint.TryParse(chosen[1], out var version)) throw new ApiValidationException("Some of this isn't right.", new Dictionary<string, string> { ["loan"] = "Choose a loan." });
            return await SaveAsync(context, id, loan, version, null, api, ct);
        });

        app.MapForm("/prospera/accounts/{id:guid}/offset/{loan:guid}/{index:int}/change", AccountPage, (HttpContext context, Guid id, Guid loan, int index, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            SaveAsync(context, id, loan, version, index, api, ct));

        app.MapForm("/prospera/accounts/{id:guid}/offset/{loan:guid}/{index:int}/remove", AccountPage, async (HttpContext context, Guid id, Guid loan, int index, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var terms = await LoanAsync(loan, api, ct);
            // With another version the place may be another's: the API refuses that, so nothing is removed.
            if (index < terms.OffsetPeriods.Periods.Count) terms.OffsetPeriods.Periods.RemoveAt(index);
            await api.SetAccountTermsAsync(new() { AccountId = $"{loan}", Version = version, Loan = terms }, ct);
            return Results.Redirect($"/prospera/accounts/{id}#offset");
        });
    }

    /// <param name="index">Its place among the loan's; null for a new one.</param>
    private static async Task<IResult> SaveAsync(HttpContext context, Guid id, Guid loan, uint version, int? index, ProsperaApiClient api, CancellationToken ct)
    {
        var typed = new RateFields(context.Request.Form);
        var period = new OffsetPeriod { AccountId = $"{id}", From = typed.OptionalDay("first_day"), To = typed.OptionalDay("last_day") };
        typed.Fields.ThrowIfWrong();
        var terms = await LoanAsync(loan, api, ct);
        var periods = terms.OffsetPeriods.Periods;
        var at = index is { } place && place < periods.Count ? place : periods.Count;
        if (at < periods.Count) periods[at] = period;
        else periods.Add(period);
        try
        {
            await api.SetAccountTermsAsync(new() { AccountId = $"{loan}", Version = version, Loan = terms }, ct);
        }
        catch (ApiValidationException e)
        {
            var prefix = $"offset_periods.periods[{at}].";
            throw LoanForms.Renamed(e, field => field == prefix + "from" || field == "offset_periods.periods" ? "first_day" : field == prefix + "to" ? "last_day" : field);
        }

        // One opened from the interest check goes back to see what it changed.
        return Results.Redirect(context.Request.Query["offset_loan"] == $"{loan}" ? $"/prospera/accounts/{loan}/interest" : $"/prospera/accounts/{id}#offset");
    }

    private static async Task<LoanTerms> LoanAsync(Guid loan, ProsperaApiClient api, CancellationToken ct) =>
        (await api.GetAccountTermsAsync($"{loan}", ct)).Loan?.Clone() ?? throw new ApiNotFoundException();
}
