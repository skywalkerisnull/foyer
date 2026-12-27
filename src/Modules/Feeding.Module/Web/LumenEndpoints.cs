using Feeding.Module.Web.Partials;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Feeding.Module.Web;

/// <summary>What the pages of a conversation ask for and send, but for the question itself.</summary>
internal static class LumenEndpoints
{
    public static void MapLumen(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/lumen/{id:int}/reply", (int id) => new RazorComponentResult<LumenReply>(new { Id = id }));
        // Taking a form is what has its token checked, in each of these.
        routes.MapPost("/lumen/{id:int}/again", async (int id, [FromForm] IFormCollection form, FeedingClient api, Household home, CancellationToken ct) =>
        {
            _ = form;
            try
            {
                await api.AskAsync(new() { ConversationId = id, Again = true, TimeZone = home.Zone.Id }, ct);
            }
            catch (ApiValidationException)
            {
                // It has been answered since, or turned off: the page says which.
            }

            return Results.LocalRedirect($"/feeding/lumen/{id}");
        });
        routes.MapPost("/lumen/{id:int}/pin", async (int id, [FromForm] IFormCollection form, FeedingClient api, CancellationToken ct) =>
        {
            await api.PinAsync(id, form["pinned"] == "yes", ct);
            return Results.LocalRedirect($"/feeding/lumen/{id}");
        });
        routes.MapPost("/lumen/{id:int}/delete", async (int id, [FromForm] IFormCollection form, FeedingClient api, CancellationToken ct) =>
        {
            _ = form;
            try
            {
                await api.DeleteAsync("lumen", id, ct);
            }
            catch (ApiNotFoundException)
            {
                // Already deleted, which is what was asked for.
            }

            return Results.LocalRedirect($"/feeding/lumen?deleted={id}");
        });
        routes.MapPost("/lumen/{id:int}/restore", async (int id, [FromForm] IFormCollection form, FeedingClient api, CancellationToken ct) =>
        {
            _ = form;
            await api.RestoreAsync("lumen", id, ct);
            return Results.LocalRedirect("/feeding/lumen");
        });
        routes.MapPost("/lumen/{id:int}/drafts/{draft:int}", async (int id, int draft, [FromForm] IFormCollection form, FeedingClient api, Household home, CancellationToken ct) =>
        {
            try
            {
                await api.ConfirmAsync(draft, Posted.From(form).Ids("row_ids").Select(n => n - 1), home.Zone.Id, ct);
            }
            catch (ApiValidationException e)
            {
                return Results.LocalRedirect($"/feeding/lumen/{id}?said={(e.Fields.ContainsKey("rows") ? "choose" : "old")}");
            }

            return Results.LocalRedirect($"/feeding/lumen/{id}");
        });
    }
}
