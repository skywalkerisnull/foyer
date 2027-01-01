using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Tablinum.Contracts.Bins.V1;

namespace Tablinum.Web;

/// <summary>The bins' small form posts, and the line another part shows of them.</summary>
internal static class BinEndpoints
{
    private const string Page = BinParts.Page;

    public static void MapBinEndpoints(this IEndpointRouteBuilder routes)
    {
        // One press, for everybody. Sent late by a phone that had no signal, it's still of the day it says.
        routes.MapPost("/bins/out", ([FromForm] string? day, [FromForm] bool? undo, HttpContext http, BinClient api, CancellationToken ct) => DoAsync(http, () => api.OutAsync(day ?? "", undo == true, ct))).RequireAuthorization(TablinumPermissions.Done);
        routes.MapPost("/bins/in", ([FromForm] string? day, [FromForm] bool? undo, HttpContext http, BinClient api, CancellationToken ct) => DoAsync(http, () => api.InAsync(day ?? "", undo == true, ct))).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/bins/pause", ([FromForm] string? bin, [FromForm] string? from, [FromForm] string? until, HttpContext http, BinClient api, CancellationToken ct) =>
            DoAsync(http, () => api.PauseAsync(new() { BinId = bin ?? "", FromDay = from ?? "", UntilDay = until ?? "" }, ct), "pause", "#away")).RequireAuthorization(TablinumPermissions.Upkeep);
        routes.MapPost("/bins/resume", ([FromForm] string? bin, HttpContext http, BinClient api, CancellationToken ct) => DoAsync(http, () => api.ResumeAsync(bin ?? "", ct), at: "#away")).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/bins/turns", ([FromForm] string[]? who, [FromForm] string? now, HttpContext http, BinClient api, CancellationToken ct) => DoAsync(http, () =>
        {
            // In the order the People page has them, from whoever's week this is.
            var people = (who ?? []).ToList();
            var first = Math.Max(0, people.IndexOf(now ?? ""));
            return api.SaveTurnsAsync(people.Skip(first).Concat(people.Take(first)), ct);
        }, "turns", "#turns")).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/bins/days/{day}/restore", (string day, [FromForm(Name = "__RequestVerificationToken")] string? _, HttpContext http, BinClient api, CancellationToken ct) => DoAsync(http, () => api.RestoreAsync(day, ct))).RequireAuthorization(TablinumPermissions.Upkeep);
        routes.MapPost("/bins/days/{day}/holiday", (string day, [FromForm] bool? undo, HttpContext http, BinClient api, CancellationToken ct) => DoAsync(http, () => api.HolidayAsync(day, undo == true, ct))).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/bins/{id:guid}/delete", async (Guid id, [FromForm] bool? sure, BinClient api, CancellationToken ct) =>
        {
            if (sure != true) return Results.LocalRedirect($"{Page}/{id}");
            await api.DeleteAsync(id.ToString(), ct);
            return Results.LocalRedirect(Page);
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        // "bins.v1": when the garden's bin next goes, for a chore that fills it. Nothing at all when none does.
        routes.MapGet("/links/garden-waste", async Task<IResult> (HttpContext http, BinClient api, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var next = (await api.DaysAsync(ct)).Days.FirstOrDefault(d => !d.Out && d.Bins.Any(b => b.GardenWaste));
            return next is null ? Results.Content("", "text/html") : new RazorComponentResult<GardenWasteLine>(new { Of = next });
        }).RequireAuthorization(Policies.Member);
    }

    private static async Task<IResult> DoAsync(HttpContext http, Func<Task> change, string of = "day", string at = "")
    {
        try
        {
            await change();
            return Results.LocalRedirect(Page + at);
        }
        catch (ApiValidationException e)
        {
            // The queue on a phone without a connection takes any page for a success but one with error= in its address, and says it.
            var why = e.Fields.Count > 0 ? string.Join(' ', e.Fields.Values) : e.Message;
            return Results.LocalRedirect($"{Page}?error={Uri.EscapeDataString(why)}&of={of}{at}");
        }
    }
}
