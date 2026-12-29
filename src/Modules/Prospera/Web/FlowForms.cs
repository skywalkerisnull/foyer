using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The choice of a period in the money flow page's menu.</summary>
internal static class FlowForms
{
    public const string Period = FlowText.Page + "/period";

    public static void MapFlowForms(this IEndpointRouteBuilder app) =>
        // A post, because it is remembered: opening a page changes nothing, whatever its address says. It goes on to the same view and account.
        app.MapForm(Period, FlowText.Page, (HttpContext context, IFormCollection form) =>
        {
            if (FlowPeriods.Find(form["period"]) is not { } chosen) return Results.Redirect(FlowText.Page);
            FlowPeriods.Save(context, chosen);
            var (query, view) = (context.Request.Query, context.Request.Query["view"].ToString());
            var time = FlowTime.Read(chosen.Slug, null, form["date"], null, chosen);
            return Results.Redirect(FlowText.Url(time, view == PlannedView.Name, view == FlowText.Categories, Guid.TryParse(query["account"], out var id) ? id.ToString() : ""));
        }, changes: false);
}
