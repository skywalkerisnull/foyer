using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The choice of a period in the money flow page's menu.</summary>
internal static class FlowForms
{
    public const string Period = FlowText.Page + "/period";

    public static void MapFlowForms(this IEndpointRouteBuilder app) =>
        // A post, because it is remembered: opening a page changes nothing, whatever its address says. It goes on to the same view and account.
        app.MapForm(Period, FlowText.Page, (HttpContext context, IFormCollection form, HouseholdClock clock) =>
        {
            var (length, pay) = (FlowPeriods.Find(form["period"]), Guid.TryParse(form["period"], out var item) ? item.ToString() : "");
            if (length is null && pay.Length == 0) return Results.Redirect(FlowText.Page);
            FlowPeriods.Save(context, length?.Slug ?? pay);
            // No date is a time that isn't over, which ends on the day it is by now: the page may have been open since yesterday.
            DateOnly? last = DayText.TryParse(form["date"], out var day) ? day : length is null ? null : clock.Today();
            var (query, view) = (context.Request.Query, context.Request.Query["view"].ToString());
            var time = new FlowTime(length?.Slug ?? "", pay, last);
            return Results.Redirect(FlowText.Url(time, view == PlannedView.Name, view == FlowText.Categories, Guid.TryParse(query["account"], out var id) ? id.ToString() : ""));
        }, changes: false);
}
