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
        routes.MapFoods();
        // Asked again by a page that's open, for a form too: nothing else in one is ever changed (live.js).
        routes.MapGet("/medicines/states", () => new RazorComponentResult<MedicineStates>()).WithMetadata(new NeedsFeatureAttribute(Switches.Medicines));
        // And the last feed, over a page that has nothing else to keep up.
        routes.MapGet("/last-feed", () => new RazorComponentResult<LastFeed>()).WithMetadata(new NoFeatureAttribute("Empty when feeds are off."));
        // What was given with no connection and has now been sent (waits.js).
        routes.MapGet("/doses/late", ([FromQuery] Guid[] id) => new RazorComponentResult<LateDoses>(new { Ids = id.Take(50).ToArray() })).WithMetadata(new NoFeatureAttribute("What was given too soon is said, whatever has been turned off since."));
        // Which pages a phone keeps for each child, when there are several (worker.js). Each is fetched again every time, as those always kept are: how old one is counts beside a medicine.
        routes.MapGet("/offline/data", async (FeedingClient api, Uses uses, Ways ways, Rights rights, HttpContext http) =>
        {
            var children = await api.BabiesAsync();
            http.Response.Headers.CacheControl = "no-store";
            // What's off for a child isn't there to be kept, and the one kept from before goes with it.
            IEnumerable<string> Pages(Baby child) => rights.Log ? ["today", "log", .. Logbook.Kinds.Where(k => uses.Of(child).Kind(k) && ways.Logs(k, child.Id)).Select(k => $"log/{k}")] : ["today"];
            if (children.Count < 2) return Results.Json(new { saves = Array.Empty<object>(), always = Array.Empty<string>() });
            var kept = children.Where(c => !c.PutAway).SelectMany(c => Pages(c).Select(p => (Page: $"/feeding/{p}", c.Id))).ToList();
            // The worker goes by the address without the child when it clears away, and one that's off for the child last looked at isn't there under that. So it's named as well, or every other child's would
            // go with it. With no stamp it isn't asked for.
            return Results.Json(new { saves = (object[])[.. kept.Select(k => new { url = $"{k.Page}?{CurrentBaby.Field}={k.Id}", stamp = Guid.NewGuid().ToString("N") }), .. kept.GroupBy(k => k.Page).Where(p => p.Count() < children.Count(c => !c.PutAway)).Select(p => new { url = p.Key })], always = Array.Empty<string>() });
        }).WithMetadata(new NoFeatureAttribute("Which pages there are of what's on."));
        routes.MapGet("/room", (bool? tile) => new RazorComponentResult<RoomNow>(new { Tile = tile ?? false })).WithMetadata(new NoFeatureAttribute("Empty when the room is off, so that it goes from a page that's open."));
        routes.MapGet("/log/panel", (Rights rights) =>
        {
            rights.Need("feed");
            return new RazorComponentResult<LogMenu>();
        }).WithMetadata(new NoFeatureAttribute("Offers what's on."));
        routes.MapGet("/log/{kind}/panel", async (string kind, int? medicine, int[]? food, int? meal, string? date, string? time, Logbook book, Rights rights) =>
        {
            rights.Need(kind);
            return Panel(kind, await book.FreshAsync(food, date, time, meal), Logbook.NoErrors, medicine);
        }).WithMetadata(new ByKindAttribute());

        // Saved: said, and the page it was opened over sees to itself (feeding.js, live.js). Not saved: the form again, where it was.
        routes.MapPost("/log/{kind}/panel", async Task<IResult> (string kind, [FromForm] IFormCollection form, Logbook book, Rights rights, HttpContext http, CancellationToken ct) =>
        {
            var posted = Posted.From(form);
            // Taken away with the form open: said in it, as the shell would blame the connection.
            var outcome = rights.Change(kind) ? await book.SaveAsync(posted.With("ended", "").With("later", ""), ct) : new(null, NotYours);
            if (outcome.Next is { } next)
            {
                // What was eaten is saved. The sheet stays, and is about the reaction to it.
                Again(http);
                http.Response.Headers["HX-Trigger"] = "feeding:changed";
                return new RazorComponentResult<LogForm>(new { Kind = "reaction", Posted = await book.FreshAsync(next.Foods, next.Date, next.Time), Panel = true, After = true });
            }

            if (outcome.Said is { } said)
            {
                http.Response.Headers["HX-Reswap"] = "none";
                // A header is ASCII, which is how this writes any other letter.
                http.Response.Headers["HX-Trigger"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["feeding:logged"] = new { said } });
                return Results.Text("");
            }

            Again(http);
            return Panel(kind, outcome.Left ?? posted, outcome.Errors, null);
        }).WithMetadata(new ByKindAttribute());
        MapChanging(routes);
    }

    /// <summary>What's already recorded, changed in the sheet over the list it's in. Deleting is by its page, which has the way to undo it.</summary>
    private static void MapChanging(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/timeline/{kind}/{id:int}/panel", async Task<IResult> (string kind, int id, bool? alone, HttpRequest request, Corrections corrections, Sittings sittings, Household home, Rights rights, Ways ways, CancellationToken ct) =>
        {
            if (!Corrections.Kinds.Contains(kind)) throw new ApiNotFoundException();
            rights.Need(kind);
            var at = TimelineAt.Of(request.Query, ways);
            if (alone != true && await sittings.TogetherAsync(kind, id, ct) is { } all) return Whole(all.Id, at, all, sittings.Of(all));
            var open = await corrections.OpenAsync(kind, id, ct);
            return One(kind, id, at, home.Today, open, new(false, open.Fields, Logbook.NoErrors));
        }).WithMetadata(new ByKindAttribute());
        routes.MapPost("/timeline/{kind}/{id:int}/panel", async Task<IResult> (string kind, int id, [FromForm] IFormCollection form, HttpContext http, Corrections corrections, Household home, Rights rights, Ways ways, CancellationToken ct) =>
        {
            if (!Corrections.Kinds.Contains(kind)) throw new ApiNotFoundException();
            var posted = Posted.From(form);
            var outcome = rights.Change(kind) ? await corrections.SaveAsync(kind, id, posted, ct) : new(false, posted, NotYours);
            if (outcome.Saved) return Saved(http);
            Again(http);
            return One(kind, id, TimelineAt.Of(http.Request.Query, ways), home.Today, await OrGoneAsync(corrections.OpenAsync(kind, id, ct)), outcome);
        }).WithMetadata(new ByKindAttribute());
        routes.MapGet("/solids/sitting/{id}/panel", async (string id, HttpRequest request, FeedingClient api, Sittings sittings, Rights rights, Ways ways, CancellationToken ct) =>
        {
            rights.Need(Sittings.Kind);
            var all = await api.SittingAsync(id, ct);
            return Whole(id, Sittings.From(request.Query, ways), all, sittings.Of(all));
        }).WithMetadata(new ByKindAttribute(Sittings.Kind));
        routes.MapPost("/solids/sitting/{id}/panel", async Task<IResult> (string id, [FromForm] IFormCollection form, HttpContext http, FeedingClient api, Sittings sittings, Rights rights, Ways ways, CancellationToken ct) =>
        {
            var (posted, at) = (Posted.From(form), Sittings.From(http.Request.Query, ways));
            var outcome = rights.Change(Sittings.Kind) ? await sittings.SaveAsync(id, posted, ct) : new(false, posted, NotYours);
            if (!outcome.Saved)
            {
                Again(http);
                return Whole(id, at, await OrGoneAsync(api.SittingAsync(id, ct)), outcome.Fields, outcome);
            }

            if (outcome.TakenOff is null) return Saved(http);
            // To the list, where it can be put back.
            http.Response.Headers["HX-Redirect"] = at.Url(done: Sittings.Done(outcome));
            return Results.Text("");
        }).WithMetadata(new ByKindAttribute(Sittings.Kind));
    }

    private static readonly IReadOnlyDictionary<string, string> NotYours = new Dictionary<string, string> { [""] = "This isn't yours to change any more. Ask an adult to do it, or to let you." };

    private static async Task<T?> OrGoneAsync<T>(Task<T> asked) where T : class
    {
        try
        {
            return await asked;
        }
        // Or turned off meanwhile, which the form says.
        catch (Exception e) when (e is ApiNotFoundException or ApiValidationException)
        {
            return null;
        }
    }

    /// <summary>The form again, where it was.</summary>
    private static void Again(HttpContext http) => (http.Response.Headers["HX-Retarget"], http.Response.Headers["HX-Reswap"]) = ("#log", "innerHTML");

    private static IResult Saved(HttpContext http)
    {
        http.Response.Headers["HX-Reswap"] = "none";
        http.Response.Headers["HX-Trigger"] = """{"feeding:logged":{"said":"Saved"}}""";
        return Results.Text("");
    }

    private static RazorComponentResult<EntryForm> One(string kind, int id, TimelineAt at, DateOnly today, Open? open, Corrected now) =>
        new(new { Kind = kind, Id = id, At = open is null ? at : at.With(open.Day, today), Fields = now.Fields, now.Errors, now.Clash, Open = open, Panel = true });
    private static RazorComponentResult<SittingForm> Whole(string id, TimelineAt at, Sitting? all, Posted fields, SittingSaved? now = null) =>
        new(new { Id = id, At = at, Sitting = all, Fields = fields, Errors = now?.Errors ?? Logbook.NoErrors, now?.Clash, Panel = true });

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
                return Results.LocalRedirect(await api.ToAsync("/feeding/medicines?deleted=true&done=taken"));
            }

            return Results.LocalRedirect(await api.ToAsync("/feeding/medicines?done=restored"));
        }).WithMetadata(new NeedsFeatureAttribute(Switches.Medicines));
        // Stopping one, or giving it again, for the child it says, without opening it. What it's to be is said, so that pressed twice is the same as once.
        routes.MapPost("/medicines/{id:int}/given", async (int id, [FromForm] IFormCollection form, FeedingClient api, Household home, Rights rights, HttpContext http, CancellationToken ct) =>
        {
            rights.Need("medicine");
            for (var again = true; ; again = false)
            {
                var medicine = await api.GetAsync<Medicine>("medicine", id, ct);
                medicine.Active = form["given"] == "true";
                var first = medicine.Active && !medicine.ForBaby.Said;
                try
                {
                    await api.ChangeAsync("medicine", id, medicine, home.Zone.Id, ct);
                    return await DoneAsync(first ? "given" : medicine.Active ? "started" : "stopped", $"{medicine.Name}: {(first ? "being given" : medicine.Active ? "being given again" : "no longer given")}");
                }
                catch (ApiChangedException) when (again)
                {
                    // Its rules were changed just then: those stay.
                }
                catch (ApiValidationException)
                {
                    // Today's app takes rules that aren't taken here. Its own page says which.
                    return await DoneAsync("rules", $"{medicine.Name} wasn't changed. Open it first: its rules need putting right");
                }
            }

            // Pressed in the list with JavaScript, it's said at the bottom and the list sees to itself (feeding.js, live.js), so nothing moves.
            async Task<IResult> DoneAsync(string done, string said)
            {
                if (await api.NameAsync() is { Length: > 0 } name) said = $"{name}: {said}";
                if (!http.Request.Headers.ContainsKey("HX-Request")) return Results.LocalRedirect(await api.ToAsync("/feeding/medicines?done=" + done));
                http.Response.Headers["HX-Trigger"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { ["feeding:logged"] = new { said } });
                return Results.Text("");
            }
        }).WithMetadata(new NeedsFeatureAttribute(Switches.Medicines));
        routes.MapPost("/foods/{kind:regex(^(food|recipe)$)}/{id:int}/restore", async (string kind, int id, [FromForm] IFormCollection form, FeedingClient api, Ways ways, HttpRequest request, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            try
            {
                await api.RestoreAsync(kind, id, ct);
            }
            catch (ApiValidationException)
            {
                // Its name has been given to another since.
                return Results.LocalRedirect(await api.ToAsync((FoodsAt.Of(request.Query, ways) with { Deleted = true }).Url("taken")));
            }

            return Results.LocalRedirect(await api.ToAsync(FoodsAt.Of(request.Query, ways).Url("restored")));
        }).WithMetadata(new NeedsFeatureAttribute(Switches.Solids));
        routes.MapPost("/timeline/{kind}/{id:int}/restore", async (string kind, int id, [FromForm] IFormCollection form, FeedingClient api, HttpRequest request, Ways ways, CancellationToken ct) =>
        {
            _ = form; // Taking a form is what has its token checked.
            // Or all that went at once with a food or a meal.
            if (kind is $"{Sittings.Kind}-food" or $"{Sittings.Kind}-meal") await api.RestoreSittingAsync($"{kind[(Sittings.Kind.Length + 1)..]}-{id}", ct);
            else await api.RestoreAsync(kind, id, ct);
            return Results.LocalRedirect(TimelineAt.Of(request.Query, ways).Url(done: "restored"));
        }).WithMetadata(new ByKindAttribute());
    }

    private static RazorComponentResult<LogForm> Panel(string kind, Posted posted, IReadOnlyDictionary<string, string> errors, int? medicine) =>
        Logbook.Kinds.Contains(kind) ? new(new { Kind = kind, Posted = posted, Errors = errors, Medicine = medicine, Panel = true }) : throw new ApiNotFoundException();
}
