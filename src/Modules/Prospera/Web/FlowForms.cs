using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Whether the money flow is drawn net, or both ways with what came back beside what went.</summary>
internal static class FlowDrawn
{
    public const string Net = "net", Both = "both";

    public static bool IsBoth(ISettings settings, HttpContext context) => settings.Get(ProsperaSettings.FlowWays, context) == Both;

    /// <summary>Keeps it for the screen. Anything else changes nothing.</summary>
    public static void Save(HttpContext context, string? chosen)
    {
        if (chosen is not (Net or Both)) return;
        context.Response.Cookies.Append(ProsperaSettings.FlowWays.Cookie!, chosen, new() { MaxAge = TimeSpan.FromDays(365), HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, IsEssential = true });
    }
}

/// <summary>What is chosen on the money flow page and remembered: a period in its menu, and which way it is drawn.</summary>
internal static class FlowForms
{
    public const string Period = FlowText.Page + "/period", Ways = FlowText.Page + "/ways";
    /// <summary>The id of the form that <see cref="Ways"/> is, for a button elsewhere on the page.</summary>
    public const string Switch = "flow-ways";

    public static void MapFlowForms(this IEndpointRouteBuilder app)
    {
        // Back to the page as it was, which the form's address has.
        app.MapForm(Ways, FlowText.Page, (HttpContext context, [FromForm] string? ways) => FlowDrawn.Save(context, ways), changes: false);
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
}
