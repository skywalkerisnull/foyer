using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The choice of a period in the money flow page's menu.</summary>
internal static class FlowForms
{
    public const string Period = FlowText.Page + "/period";

    public static void MapFlowForms(this IEndpointRouteBuilder app) =>
        // A post, because it is remembered: opening a page changes nothing, whatever its address says. It goes on to the same view and account.
        app.MapForm(Period, FlowText.Page, async (HttpContext context, IFormCollection form, HouseholdClock clock, ProsperaApiClient api, CancellationToken ct) =>
        {
            var (length, pay) = (FlowPeriods.Find(form["period"]), Guid.TryParse(form["period"], out var item) ? item.ToString() : "");
            if (length is null && pay.Length == 0) return Results.Redirect(FlowText.Page);
            if (length is not null) FlowPeriods.Save(context, length.Slug);
            else
            {
                // One that has ended is shown and not kept: the menu has a link for it, but the page may have been open since before.
                try
                {
                    var flow = await api.GetFlowAsync(new() { Period = FlowPeriod.PayCycle, PayItemId = pay }, ct);
                    if (flow.Pays.Any(p => p.ItemId == pay && !p.Past)) FlowPeriods.Save(context, pay);
                }
                catch (ApiNotFoundException) { return Results.Redirect(FlowText.Page); }
            }

            // No date is a time that isn't over, which ends on the day it is by now: the page may have been open since yesterday.
            DateOnly? last = DayText.TryParse(form["date"], out var day) ? day : length is null ? null : clock.Today();
            var (query, view) = (context.Request.Query, context.Request.Query["view"].ToString());
            var time = new FlowTime(length?.Slug ?? "", pay, last);
            return Results.Redirect(FlowText.Url(time, view == PlannedView.Name, view == FlowText.Categories, Guid.TryParse(query["account"], out var id) ? id.ToString() : ""));
        }, changes: false);
}
