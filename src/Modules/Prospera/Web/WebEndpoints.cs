namespace Prospera.Server.Web;

/// <summary>Non-page endpoints of the web front end: form posts and htmx fragments.</summary>
internal static class WebEndpoints
{
    public static void MapWebEndpoints(this IEndpointRouteBuilder app)
    {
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
        app.MapFlowForms();
        app.MapSettlingForms();
        app.MapForecastForms();
        app.MapScenarioForms();
        app.MapGoalForms();
        app.MapBankFeedForms();
        app.MapReconcileForms();
        app.MapLoanForms();
        app.MapPaidRateForms();
        app.MapShareForms();
        app.MapShareReportForms();
        app.MapOffsetForms();
        app.MapSearch();
        app.MapAttention();
        app.MapAssistantForms();
        app.MapStartAgainForms();
        app.MapExports();
    }
}
