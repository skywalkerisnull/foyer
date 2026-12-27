using Microsoft.AspNetCore.Mvc;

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
        app.MapSetupForms();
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
        app.MapAttention();
        app.MapAssistantForms();
        app.MapExports();
    }
}
