using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of the goals page.</summary>
internal static class GoalForms
{
    public const string Page = "/goals";

    /// <summary>What an envelope's id follows in the one list of places a goal can be.</summary>
    public const string EnvelopePrefix = "envelope:";

    /// <summary>The page with the form open to add a goal for an envelope.</summary>
    public static string AddFor(string envelopeId) => $"{Page}?envelope={envelopeId}";

    public static void MapGoalForms(this WebApplication app)
    {
        app.MapForm("/goals/add", Page, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var place = form["account_id"].ToString();
            var isEnvelope = place.StartsWith(EnvelopePrefix, StringComparison.Ordinal);
            var request = new CreateGoalRequest { Name = form["name"].ToString(), TargetCents = Target(typed, form), TargetDate = Date(typed, form) };
            if (isEnvelope) request.EnvelopeId = place[EnvelopePrefix.Length..];
            else request.AccountId = place;
            typed.ThrowIfWrong();
            try
            {
                await api.CreateGoalAsync(request, ct);
            }
            catch (ApiValidationException ex) when (ex.Fields.ContainsKey("envelope_id"))
            {
                // Both are chosen in one list.
                throw new ApiValidationException(ex.Message, ex.Fields.ToDictionary(f => f.Key == "envelope_id" ? "account_id" : f.Key, f => f.Value));
            }

            // Without the query, which would open the form again.
            return Results.LocalRedirect(Page);
        });

        app.MapForm("/goals/{id:guid}/amount", Page, async (Guid id, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            // From this week on.
            var request = new SetEnvelopeAmountRequest { Id = form["envelope_id"].ToString(), WeeklyCents = typed.PositiveCents("weekly_cents", form["weekly_cents"], orZero: true) };
            typed.ThrowIfWrong();
            await api.SetEnvelopeAmountAsync(request, ct);
        });

        app.MapForm("/goals/{id:guid}/edit", Page, async (Guid id, [FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new UpdateGoalRequest { Id = id.ToString(), Version = version, Name = form["name"].ToString(), TargetCents = Target(typed, form), TargetDate = Date(typed, form) };
            typed.ThrowIfWrong();
            await api.UpdateGoalAsync(request, ct);
        });

        app.MapForm("/goals/{id:guid}/move", Page, (Guid id, [FromForm] int position, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.MoveGoalAsync(new() { Id = id.ToString(), Position = position }, ct));

        app.MapForm("/goals/{id:guid}/delete", Page, (Guid id, ProsperaApiClient api, CancellationToken ct) => api.DeleteGoalAsync(id.ToString(), ct));
    }

    // The API knows whether the account is a debt, and refuses zero when it isn't.
    private static long Target(TypedFields typed, IFormCollection form) => typed.PositiveCents("target_cents", form["target_cents"], orZero: true);

    private static Google.Type.Date? Date(TypedFields typed, IFormCollection form) => string.IsNullOrWhiteSpace(form["target_date"]) ? null : typed.Day("target_date", form["target_date"]);
}
