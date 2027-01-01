using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using Tablinum.Contracts.Upkeep.V1;
using Tablinum.Infrastructure;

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

        routes.MapPost("/papers/{id:guid}/delete", async (Guid id, [FromForm] Guid? thing, [FromForm] Guid? job, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeletePaperAsync(id.ToString(), ct);
            return Results.LocalRedirect(job is not null ? $"/tablinum/upkeep/{job}#papers" : $"/tablinum/things/{thing}#papers");
        }).RequireAuthorization(TablinumPermissions.Things);

        // One answer of a round. It comes back to the round, or to what was done once that was the last room.
        routes.MapPost("/upkeep/{id:guid}/rooms/{room:guid}", async (Guid id, Guid room, [FromForm] string? round, [FromForm] string? result, [FromForm] string? note, TablinumClient api, HttpContext http, HomeClock clock, CancellationToken ct) =>
        {
            try
            {
                var done = await api.CheckRoomAsync(new CheckRoomRequest
                {
                    Id = id.ToString(), RoomId = room.ToString(), Round = round ?? "", Note = note ?? "", On = Later.Day(http, clock),
                    Result = result switch { "fine" => RoomResult.Fine, "battery" => RoomResult.BatteryChanged, "needs" => RoomResult.NeedsSomething, _ => RoomResult.Unspecified },
                }, ct);
                return Results.LocalRedirect(done.Work is null ? $"/tablinum/upkeep/{id}#rooms" : $"/tablinum/upkeep?done={done.Work.Id}");
            }
            catch (ApiValidationException why)
            {
                return Results.LocalRedirect(Later.Refused($"/tablinum/upkeep/{id}", why));
            }
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/upkeep/{id:guid}/booking/cancel", async (Guid id, [FromForm] string? revision, TablinumClient api, CancellationToken ct) =>
        {
            try
            {
                await api.CancelBookingAsync(new CancelBookingRequest { Id = id.ToString(), Revision = revision ?? "" }, ct);
                return Results.LocalRedirect($"/tablinum/upkeep/{id}");
            }
            catch (ApiValidationException why)
            {
                return Results.LocalRedirect(Later.Refused($"/tablinum/upkeep/{id}", why));
            }
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/low", async ([FromForm] Guid? room, [FromForm] string? person, TablinumClient api, CancellationToken ct) =>
        {
            if (room is null) return Results.LocalRedirect("/tablinum/low");
            try
            {
                return Results.LocalRedirect($"/tablinum/upkeep/{(await api.LowBatteryAsync(new ReportLowBatteryRequest { Id = room.ToString(), PersonId = person ?? "" }, ct)).Id}");
            }
            catch (ApiValidationException why)
            {
                return Results.LocalRedirect(Later.Refused("/tablinum/low", why));
            }
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/rooms/{id:guid}/delete", async (Guid id, [FromForm] Guid thing, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeleteRoomAsync(id.ToString(), ct);
            return Results.LocalRedirect($"/tablinum/things/{thing}#rooms");
        }).RequireAuthorization(TablinumPermissions.Things);

        routes.MapGet("/offline/data", Later.KeepAsync).RequireAuthorization(Policies.Member);

        // "Done", with nothing more to say. From wherever it was pressed, back to there.
        routes.MapPost("/upkeep/{id:guid}/done", async (Guid id, [FromForm] string? round, [FromForm] Guid? thing, TablinumClient api, HttpContext http, HomeClock clock, CancellationToken ct) =>
        {
            var page = thing is null ? "/tablinum/upkeep" : $"/tablinum/things/{thing}";
            try
            {
                return Results.LocalRedirect($"{page}?done={(await api.FinishAsync(new FinishJobRequest { Id = id.ToString(), Round = round ?? "", DoneOn = Later.Day(http, clock) }, ct)).Work.Id}");
            }
            catch (ApiValidationException why)
            {
                return Results.LocalRedirect(Later.Is(http) ? Later.Refused(page, why) : page + "?error=done");
            }
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/upkeep/{id:guid}/delete", async (Guid id, [FromForm] Guid? thing, TablinumClient api, CancellationToken ct) =>
        {
            await api.DeleteJobAsync(id.ToString(), ct);
            return Results.LocalRedirect(thing is null ? "/tablinum/upkeep" : $"/tablinum/things/{thing}");
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/upkeep/{id:guid}/uses/{consumable:guid}/remove", async (Guid id, Guid consumable, [FromForm(Name = "__RequestVerificationToken")] string? _, TablinumClient api, CancellationToken ct) =>
        {
            // Only this goes. When somebody saves the job in between, it's read again as they left it.
            for (var tries = 3; ; tries--)
            {
                var job = await api.JobAsync(id.ToString(), ct);
                try
                {
                    if (job.Uses.FirstOrDefault(u => u.ConsumableId == consumable.ToString()) is { } use)
                    {
                        job.Uses.Remove(use);
                        await api.SaveAsync(job, ct);
                    }

                    return Results.LocalRedirect($"/tablinum/upkeep/{id}#uses");
                }
                catch (ApiValidationException e) when (tries > 0 && e.Fields.ContainsKey("revision"))
                {
                }
            }
        }).RequireAuthorization(TablinumPermissions.Upkeep);

        routes.MapPost("/work/{id:guid}/undo", async (Guid id, [FromForm] Guid? thing, [FromForm] Guid? job, [FromForm] string? list, TablinumClient api, CancellationToken ct) =>
        {
            try
            {
                await api.DeleteWorkAsync(id.ToString(), ct);
            }
            catch (ApiNotFoundException)
            {
                // Taken back already.
            }

            return Results.LocalRedirect(job is not null ? $"/tablinum/upkeep/{job}" : thing is not null ? $"/tablinum/things/{thing}" : list == "done" ? "/tablinum/upkeep/done" : "/tablinum/upkeep");
        }).RequireAuthorization(TablinumPermissions.Done);

        routes.MapPost("/consumables/{id:guid}/count", async (Guid id, [FromForm] string? left, [FromForm] string? bought, [FromForm] string? purchase, TablinumClient api, CancellationToken ct) =>
        {
            // As typed: "1,500" and "1e3" are answered on the page, like any other that isn't a count.
            var number = int.TryParse((bought ?? left)?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
            var count = new CountConsumableRequest { Id = id.ToString() };
            if (bought is not null) (count.Bought, count.PurchaseId) = (number, purchase ?? ""); else count.Left = number;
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
