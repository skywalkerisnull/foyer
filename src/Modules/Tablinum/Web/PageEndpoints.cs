using Microsoft.AspNetCore.Mvc;
using Tablinum.Contracts.Upkeep.V1;

namespace Tablinum.Web;

/// <summary>The small form posts, each through the API and then to a page, and a paper's file. The longer forms are their pages' own.</summary>
internal static class PageEndpoints
{
    public static void MapPageEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/papers/{id:guid}/file", async (Guid id, TablinumClient api, HttpContext http, CancellationToken ct) =>
        {
            var file = await api.PaperFileAsync(id.ToString(), ct);
            http.Response.Headers.ContentSecurityPolicy = GivenFile.Policy;
            http.Response.Headers.ContentDisposition = file.Disposition;
            return Results.Bytes(file.Content, file.Type);
        });

        routes.MapPost("/things/{id:guid}/delete", async (Guid id, [FromForm] bool? sure, TablinumClient api, CancellationToken ct) =>
        {
            if (sure != true) return Results.LocalRedirect($"/tablinum/things/{id}/edit");
            await api.DeleteThingAsync(id.ToString(), ct);
            return Results.LocalRedirect("/tablinum/things");
        }).RequireAuthorization(TablinumPermissions.Things);

        routes.MapPost("/papers/{id:guid}/delete", async (Guid id, [FromForm] Guid thing, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeletePaperAsync(id.ToString(), ct);
            return Results.LocalRedirect($"/tablinum/things/{thing}#papers");
        }).RequireAuthorization(TablinumPermissions.Things);

        // "Done", with nothing more to say. From wherever it was pressed, back to there.
        routes.MapPost("/upkeep/{id:guid}/done", async (Guid id, [FromForm] string? due, [FromForm] Guid? thing, TablinumClient api, CancellationToken ct) =>
        {
            var page = thing is null ? "/tablinum/upkeep" : $"/tablinum/things/{thing}";
            try
            {
                return Results.LocalRedirect($"{page}?done={(await api.FinishAsync(new FinishJobRequest { Id = id.ToString(), Due = due ?? "" }, ct)).Work.Id}");
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect(page + "?error=done");
            }
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/upkeep/{id:guid}/delete", async (Guid id, [FromForm] Guid thing, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeleteJobAsync(id.ToString(), ct);
            return Results.LocalRedirect($"/tablinum/things/{thing}");
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/upkeep/{id:guid}/uses/{consumable:guid}/remove", async (Guid id, Guid consumable, [FromForm(Name = "__RequestVerificationToken")] string? _, TablinumClient api, CancellationToken ct) =>
        {
            var job = await api.JobAsync(id.ToString(), ct);
            if (job.Uses.FirstOrDefault(u => u.ConsumableId == consumable.ToString()) is { } use)
            {
                job.Uses.Remove(use);
                await api.SaveAsync(job, ct);
            }

            return Results.LocalRedirect($"/tablinum/upkeep/{id}#uses");
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/work/{id:guid}/undo", async (Guid id, [FromForm] Guid? thing, [FromForm] Guid? job, TablinumClient api, CancellationToken ct) =>
        {
            try
            {
                await api.DeleteWorkAsync(id.ToString(), ct);
            }
            catch (ApiNotFoundException)
            {
                // Taken back already.
            }

            return Results.LocalRedirect(job is not null ? $"/tablinum/upkeep/{job}" : thing is not null ? $"/tablinum/things/{thing}" : "/tablinum/upkeep");
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/consumables/{id:guid}/count", async (Guid id, [FromForm] int? left, [FromForm] int? bought, TablinumClient api, CancellationToken ct) =>
        {
            var count = new CountConsumableRequest { Id = id.ToString() };
            if (bought is { } more) count.Bought = more; else count.Left = left ?? -1;
            try
            {
                await api.CountAsync(count, ct);
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect("/tablinum/consumables?error=count");
            }

            return Results.LocalRedirect($"/tablinum/consumables#c-{id}");
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/consumables/{id:guid}/delete", async (Guid id, [FromForm(Name = "__RequestVerificationToken")] string? _, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeleteConsumableAsync(id.ToString(), ct);
            return Results.LocalRedirect("/tablinum/consumables");
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/trades/{id:guid}/delete", async (Guid id, [FromForm(Name = "__RequestVerificationToken")] string? _, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeleteTradeAsync(id.ToString(), ct);
            return Results.LocalRedirect("/tablinum/trades");
        }).RequireAuthorization(TablinumPermissions.Upkeep);
    }
}
