using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of the goals page.</summary>
internal static class GoalForms
{
    public const string Page = "/goals";

    public static void MapGoalForms(this WebApplication app)
    {
        app.MapForm("/goals/add", Page, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var request = new CreateGoalRequest { Name = form["name"].ToString(), AccountId = form["account_id"].ToString(), TargetCents = Target(typed, form), TargetDate = Date(typed, form) };
            typed.ThrowIfWrong();
            await api.CreateGoalAsync(request, ct);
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
