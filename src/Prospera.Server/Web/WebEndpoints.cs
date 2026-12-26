using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>Non-page endpoints of the web front end: form posts and htmx fragments.</summary>
internal static class WebEndpoints
{
    public static void MapWebEndpoints(this WebApplication app)
    {
        // The form parameter is what makes it antiforgery-checked. Any sign-in may, with the role or without.
        app.MapPost("/signout", (HttpContext context, [FromForm] string? _) => SignInAgain.SignOutAsync(context))
            .RequireAuthorization(p => p.RequireAuthenticatedUser());

        app.MapPost("/theme", (HttpContext context, [FromForm] string? theme) =>
        {
            Theme.Save(context, theme);
            return Results.Redirect(FormPage.Of(context));
        });

        app.MapWhole();
        app.MapPeopleForms();
        app.MapImportForms();
        app.MapAccountForms();
        app.MapTransactionForms();
        app.MapCategoryForms();
        app.MapTransferForms();
        app.MapRecurringForms();
        app.MapBudgetForms();
        app.MapSharingForms();
        app.MapSettlingForms();
        app.MapForecastForms();
        app.MapScenarioForms();
        app.MapGoalForms();
        app.MapReconcileForms();
        app.MapLoanForms();
        app.MapShareForms();
        app.MapOffsetForms();
        app.MapSearch();
        app.MapAssistantForms();
        app.MapExports();
    }

    private static void MapPeopleForms(this WebApplication app)
    {
        app.MapForm("/choose/link", "/choose", async (HttpContext context, [FromForm(Name = "person_id")] string? personId,
            [FromForm(Name = "new_display_name")] string? newName, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.LinkMeAsync(personId == "new" ? new() { NewDisplayName = newName ?? "" } : new() { PersonId = NotEmpty("person_id", personId, "Choose who you are.") }, ct);
            return Results.Redirect(LocalUrl.Safe(context.Request.Query["return"]));
        }).WithMetadata(new ChoosesPersonAttribute());

        app.MapForm("/people/add", "/people", ([FromForm(Name = "display_name")] string? name, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.CreatePersonAsync(new() { DisplayName = name ?? "" }, ct));

        app.MapForm("/people/{id}/rename", "/people", (string id, [FromForm(Name = "display_name")] string? name, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.RenamePersonAsync(new() { Id = id, DisplayName = name ?? "", Version = version }, ct));

        app.MapForm("/people/{id}/unlink", "/people", (string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.UnlinkPersonAsync(new() { Id = id, Version = version }, ct));

        app.MapForm("/people/{id}/delete", "/people", (string id, ProsperaApiClient api, CancellationToken ct) => api.DeletePersonAsync(id, ct));
    }

    private static string NotEmpty(string field, string? value, string message) =>
        string.IsNullOrWhiteSpace(value) ? throw new ApiValidationException(message, new Dictionary<string, string> { [field] = message }) : value;
}
