using System.Net;
using Microsoft.AspNetCore.Mvc;
using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.Web;

/// <summary>The buttons: plain form posts that come back to their page. Forms with boxes to fill in are handled by their own pages.</summary>
internal static class GardenEndpoints
{
    public static void MapGardenEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/_parts/jobs", async (PotagerClient api, CancellationToken ct) =>
            Results.Content((await api.JobsAsync(ct)).Jobs.Count is > 0 and var n ? $"<b>{n}<span class=\"unseen\"> to do</span></b>" : "", "text/html"));

        routes.MapGet("/offline/data", Later.KeepAsync).RequireAuthorization(Policies.Member);

        routes.MapPost("/jobs/done", ([FromForm] string id, [FromForm] string? at, HttpContext http, GardenClock clock, PotagerClient api, CancellationToken ct) => JobAsync(http, () => api.DoneAsync(id, Later.Day(http, at, clock), ct))).RequireAuthorization(PotagerPolicies.Jobs);
        routes.MapPost("/jobs/undo", ([FromForm] string id, [FromForm] string? on, HttpContext http, PotagerClient api, CancellationToken ct) => JobAsync(http, () => api.UndoAsync(id, on ?? "", ct))).RequireAuthorization(PotagerPolicies.Jobs);

        // Filled, or its float read and nothing added.
        async Task<IResult> Fill(Guid bed, string id, string? at, Found? found, string? from, bool onlyLooked, HttpContext http, GardenClock clock, PotagerClient api, CancellationToken ct)
        {
            var page = from == "jobs" ? "/potager/jobs" : "/potager/beds/" + bed;
            try
            {
                await api.FillAsync(new() { BedId = bed.ToString(), Id = id, Found = found ?? Found.Unspecified, OnlyLooked = onlyLooked, FilledAt = Later.Moment(http, at, clock) }, ct);
                return Results.LocalRedirect(page);
            }
            catch (ApiValidationException ex)
            {
                return Results.LocalRedirect(Later.Is(http) ? Later.Refused(page, ex) : $"/potager/beds/{bed}?kept=1");
            }
        }
        routes.MapPost("/beds/{bed:guid}/fill", (Guid bed, [FromForm] string id, [FromForm] string? at, [FromForm] Found? found, [FromForm] string? from, HttpContext http, GardenClock clock, PotagerClient api, CancellationToken ct) =>
            Fill(bed, id, at, found, from, false, http, clock, api, ct)).RequireAuthorization(PotagerPolicies.Jobs).WithMetadata(new NeedsFeatureAttribute(Switches.Wicking));
        routes.MapPost("/beds/{bed:guid}/float", (Guid bed, [FromForm] string id, [FromForm] string? at, [FromForm] Found? found, HttpContext http, GardenClock clock, PotagerClient api, CancellationToken ct) =>
            Fill(bed, id, at, found, null, true, http, clock, api, ct)).RequireAuthorization(PotagerPolicies.Jobs).WithMetadata(new NeedsFeatureAttribute(Switches.Wicking));
        routes.MapPost("/fills/delete", async ([FromForm] string id, [FromForm] Guid bed, PotagerClient api, CancellationToken ct) =>
        {
            await api.RemoveFillAsync(id, ct);
            return Results.LocalRedirect("/potager/beds/" + bed);
        }).RequireAuthorization(PotagerPolicies.Jobs).WithMetadata(new NeedsFeatureAttribute(Switches.Wicking));

        routes.MapPost("/beds/delete", ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemoveBedAsync(id, ct), "/potager/garden", $"/potager/beds/{WebUtility.UrlEncode(id)}/edit")).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/areas/delete", ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemoveAreaAsync(id, ct), "/potager/garden/edit", $"/potager/garden/setup?area={WebUtility.UrlEncode(id)}")).RequireAuthorization(PotagerPolicies.Plan).WithMetadata(new NeedsFeatureAttribute(Switches.Map));
        routes.MapPost("/supports/delete", ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemoveSupportAsync(id, ct), "/potager/garden", $"/potager/supports/{WebUtility.UrlEncode(id)}")).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/grounds/delete", ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemoveGroundAsync(id, ct), "/potager/garden", $"/potager/grounds/{WebUtility.UrlEncode(id)}")).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/chores/{id:guid}/skip", (Guid id, [FromForm] string? due, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.SkipChoreAsync(id.ToString(), due ?? "", ct), "/potager/chores/" + id, "/potager/chores/" + id)).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/chores/{id:guid}/cancel", (Guid id, [FromForm] IFormCollection _, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.CancelChoreBookingAsync(id.ToString(), ct), "/potager/chores/" + id, "/potager/chores/" + id)).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/chores/{id:guid}/delete", (Guid id, [FromForm] IFormCollection _, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemoveChoreAsync(id.ToString(), ct), "/potager/chores", "/potager/chores/" + id)).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/chores/{id:guid}/undo", (Guid id, [FromForm] string record, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemoveChoreRecordAsync(record, ct), "/potager/chores/" + id, "/potager/chores/" + id)).RequireAuthorization(PotagerPolicies.Jobs);
        routes.MapPost("/spray/products/delete", async ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
        {
            await api.RemoveSprayProductAsync(id, ct);
            return Results.LocalRedirect("/potager/spray");
        }).RequireAuthorization(PotagerPolicies.Spray);
        routes.MapPost("/spray/delete", async ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
        {
            await api.RemoveSprayAsync(id, ct);
            return Results.LocalRedirect("/potager/spray#diary");
        }).RequireAuthorization(PotagerPolicies.Spray);
        routes.MapPost("/spray/products/days", async ([FromForm] string id, [FromForm] string? days, [FromForm] bool wrong, [FromForm] string[] sprays, PotagerClient api, CancellationToken ct) =>
        {
            var request = new CorrectSprayDaysRequest { ProductId = id, WereWrong = wrong, SprayIds = { sprays } };
            // Empty is none on the label.
            if (!string.IsNullOrEmpty(days)) request.WithholdingDays = int.TryParse(days, out var its) ? its : -1;
            try
            {
                await api.CorrectSprayDaysAsync(request, ct);
            }
            catch (ApiValidationException)
            {
                // Changed since: its page asks again, about what it is now.
            }

            return Results.LocalRedirect("/potager/spray/products/" + WebUtility.UrlEncode(id));
        }).RequireAuthorization(PotagerPolicies.Spray);
        routes.MapPost("/spray/tell", async ([FromForm] string? product, PotagerClient api, CancellationToken ct) =>
        {
            await api.AskForSprayWindowAsync(product ?? "", ct);
            return Results.LocalRedirect("/potager/spray" + (string.IsNullOrEmpty(product) ? "" : "?for=" + WebUtility.UrlEncode(product)));
        }).RequireAuthorization(PotagerPolicies.Spray).WithMetadata(new NeedsFeatureAttribute(Switches.Spraying));
        routes.MapPost("/spray/stop", async ([FromForm] string id, [FromForm] string? product, PotagerClient api, CancellationToken ct) =>
        {
            await api.StopAskingForSprayWindowAsync(id, ct);
            return Results.LocalRedirect("/potager/spray" + (string.IsNullOrEmpty(product) ? "" : "?for=" + WebUtility.UrlEncode(product)));
        }).RequireAuthorization(PotagerPolicies.Spray);
        // Back to what it was about, in the garden being changed.
        routes.MapPost("/garden/undo", async ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
        {
            try
            {
                return Results.LocalRedirect("/potager/garden/edit" + ((await api.UndoMoveAsync(id, ct)).Bed is { } bed ? "?bed=" + bed.Id : ""));
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect("/potager/garden/edit?kept=1");
            }
        }).RequireAuthorization(PotagerPolicies.Plan).WithMetadata(new NeedsFeatureAttribute(Switches.Map));
        routes.MapPost("/plants/delete", ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemovePlantAsync(id, ct), "/potager/plants", $"/potager/plants/{WebUtility.UrlEncode(id)}")).RequireAuthorization(PotagerPolicies.Plan);
        routes.MapPost("/seeds/delete", async ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
        {
            await api.RemoveSeedAsync(id, ct);
            return Results.LocalRedirect("/potager/seeds");
        }).RequireAuthorization(PotagerPolicies.Plan).WithMetadata(new NeedsFeatureAttribute(Switches.Seeds));
        routes.MapPost("/plantings/delete", ([FromForm] string id, PotagerClient api, CancellationToken ct) =>
            RemoveAsync(() => api.RemovePlantingAsync(id, ct), "/potager/garden", $"/potager/plantings/{WebUtility.UrlEncode(id)}")).RequireAuthorization(PotagerPolicies.Plan);

        // Back to the season it was on, with the harvest's id so the page can say how it went.
        routes.MapPost("/harvests/pantry", async ([FromForm] string id, [FromForm] string? on, PotagerClient api, CancellationToken ct) =>
        {
            var went = await api.PutInPantryAsync(id, ct);
            return Results.LocalRedirect(Harvests(on, went.Pantry));
        }).RequireAuthorization(PotagerPolicies.Harvests);
        routes.MapPost("/harvests/delete", async ([FromForm] string id, [FromForm] string? on, PotagerClient api, CancellationToken ct) =>
        {
            await api.RemoveHarvestAsync(id, ct);
            return Results.LocalRedirect(Harvests(on, null));
        }).RequireAuthorization(PotagerPolicies.Harvests);
    }

    /// <summary>The harvests page for a day's season, saying what became of the pantry.</summary>
    public static string Harvests(string? on, Pantry? pantry) => "/potager/harvests?on=" + WebUtility.UrlEncode(on ?? "") + pantry switch
    {
        Pantry.Ready => "&pantry=in",
        Pantry.NotAnswering => "&pantry=waiting",
        Pantry.Refused => "&pantry=refused",
        _ => "",
    };

    private static async Task<IResult> JobAsync(HttpContext http, Func<Task> tick)
    {
        try
        {
            await tick();
        }
        catch (ApiValidationException ex)
        {
            // From a page that was open when wicking boxes were turned off, or a box was filled: what's there now is the answer.
            return Results.LocalRedirect(Later.Is(http) ? Later.Refused("/potager/jobs", ex) : ex.Fields.Count == 0 ? "/potager/jobs?kept=off" : "/potager/jobs?kept=1");
        }

        return Results.LocalRedirect("/potager/jobs");
    }

    private static async Task<IResult> RemoveAsync(Func<Task> remove, string then, string stay)
    {
        try
        {
            await remove();
            return Results.LocalRedirect(then);
        }
        catch (ApiValidationException)
        {
            // The one reason there is, in the page's own words.
            return Results.LocalRedirect(stay + (stay.Contains('?') ? "&" : "?") + "kept=1");
        }
    }
}
