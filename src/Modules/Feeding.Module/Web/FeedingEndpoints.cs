using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Module.Web.Partials;
using Foyer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Feeding.Module.Web;

/// <summary>Pieces of pages for htmx: the same components the pages use. Without JavaScript none of these is asked for.</summary>
internal static class FeedingEndpoints
{
    public static void MapPieces(this IEndpointRouteBuilder routes)
    {
        MapUndo(routes);
        // Asked again by a page that's open, for a form too: nothing else in one is ever changed (live.js).
        routes.MapGet("/medicines/states", () => new RazorComponentResult<MedicineStates>());
        // What was given with no connection and has now been sent (waits.js).
        routes.MapGet("/doses/late", ([FromQuery] Guid[] id) => new RazorComponentResult<LateDoses>(new { Ids = id.Take(50).ToArray() }));
        routes.MapGet("/room", (bool? tile) => new RazorComponentResult<RoomNow>(new { Tile = tile ?? false }));
        routes.MapGet("/log/panel", (Rights rights) =>
        {
            rights.Need("feed");
            return new RazorComponentResult<LogMenu>();
        });
        routes.MapGet("/log/{kind}/panel", (string kind, int? medicine, int[]? food, int? meal, string? date, string? time, Logbook book, Rights rights) =>
        {
            rights.Need(kind);
            return Panel(kind, book.Fresh(food, date, time, meal), Logbook.NoErrors, medicine);
        });

        // Saved: said, and the page it was opened over sees to itself (feeding.js, live.js). Not saved: the form again, where it was.
        routes.MapPost("/log/{kind}/panel", async Task<IResult> (string kind, [FromForm] IFormCollection form, Logbook book, Rights rights, HttpContext http, CancellationToken ct) =>
        {
            var posted = Posted.From(form);
            // Taken away with the form open: said in it, as the shell would blame the connection.
            var outcome = rights.Change(kind) ? await book.SaveAsync(posted.With("ended", "").With("later", ""), ct) : new(null, new Dictionary<string, string> { [""] = "This isn't yours to change any more. Ask an adult to do it, or to let you." });
            if (outcome.Said is { } said)
            {
                http.Response.Headers["HX-Reswap"] = "none";
                // A header is ASCII, which is how this writes any other letter.
                http.Response.Headers["HX-Trigger"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["feeding:logged"] = new { said } });
                return Results.Text("");
            }

            http.Response.Headers["HX-Retarget"] = "#log";
            http.Response.Headers["HX-Reswap"] = "innerHTML";
            return Panel(kind, posted, outcome.Errors, null);
        });
    }

    private static void MapUndo(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/medicines/{id:int}/restore", async (int id, [FromForm] IFormCollection form, FeedingClient api, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            try
            {
                await api.RestoreAsync("medicine", id, ct);
            }
            catch (ApiValidationException)
            {
                return Results.LocalRedirect("/feeding/medicines?deleted=true&done=taken");
            }

            return Results.LocalRedirect("/feeding/medicines?done=restored");
        });
        // Stopping one, or giving it again, without opening it. What it's to be is said, so that pressed twice is the same as once.
        routes.MapPost("/medicines/{id:int}/given", async (int id, [FromForm] IFormCollection form, FeedingClient api, Household home, Rights rights, HttpContext http, CancellationToken ct) =>
        {
            rights.Need("medicine");
            for (var again = true; ; again = false)
            {
                var medicine = await api.GetAsync<Medicine>("medicine", id, ct);
                medicine.Active = form["given"] == "true";
                try
                {
                    await api.ChangeAsync("medicine", id, medicine, home.Zone.Id, ct);
                    return Done(medicine.Active ? "started" : "stopped", $"{medicine.Name}: {(medicine.Active ? "being given again" : "no longer given")}");
                }
                catch (ApiChangedException) when (again)
                {
                    // Its rules were changed just then: those stay.
                }
                catch (ApiValidationException)
                {
                    // Today's app takes rules that aren't taken here. Its own page says which.
                    return Done("rules", $"{medicine.Name} wasn't changed. Open it first: its rules need putting right");
                }
            }

            // Pressed in the list with JavaScript, it's said at the bottom and the list sees to itself (feeding.js, live.js), so nothing moves.
            IResult Done(string done, string said)
            {
                if (!http.Request.Headers.ContainsKey("HX-Request")) return Results.LocalRedirect("/feeding/medicines?done=" + done);
                http.Response.Headers["HX-Trigger"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["feeding:logged"] = new { said } });
                return Results.Text("");
            }
        });
        routes.MapPost("/foods/{kind:regex(^(food|recipe)$)}/{id:int}/restore", async (string kind, int id, [FromForm] IFormCollection form, FeedingClient api, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            try
            {
                await api.RestoreAsync(kind, id, ct);
            }
            catch (ApiValidationException)
            {
                // Its name has been given to another since.
                return Results.LocalRedirect("/feeding/foods?deleted=true&done=taken");
            }

            return Results.LocalRedirect("/feeding/foods?done=restored");
        });
        routes.MapPost("/solids/sitting/{id}/restore", async (string id, [FromForm] IFormCollection form, FeedingClient api, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            await api.RestoreSittingAsync(id, ct);
            return Results.LocalRedirect("/feeding/solids?done=restored");
        });
        routes.MapPost("/timeline/{kind}/{id:int}/restore", async (string kind, int id, [FromForm] IFormCollection form, FeedingClient api, HttpRequest request, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            await api.RestoreAsync(kind, id, ct);
            return Results.LocalRedirect(TimelineAt.Of(request.Query).Url(done: "restored"));
        });
    }

    private static RazorComponentResult<LogForm> Panel(string kind, Posted posted, IReadOnlyDictionary<string, string> errors, int? medicine) =>
        Logbook.Kinds.Contains(kind) ? new(new { Kind = kind, Posted = posted, Errors = errors, Medicine = medicine, Panel = true }) : throw new ApiNotFoundException();
}
