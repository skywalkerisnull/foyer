using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Way = Foyer.Contracts.Home.V1.MovingWay;

namespace Foyer.Host.Moving;

/// <summary>The moving pages' presses. What's typed is saved by the page itself, so that it's still there when something's wrong with it.</summary>
internal static class MovingEndpoints
{
    public const string Page = "/moving", Preview = "/moving/preview", Things = "/moving/things";

    public static void MapMovingEndpoints(this WebApplication app)
    {
        app.MapPost("/moving/cancel", ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) => PressAsync(Page, Page + "?said=cancelled", () => api.CancelMoveAsync(ct))).RequireAuthorization(Policies.Adult);
        // One room's. "rest" is the button that says the others there come.
        app.MapPost(Things, async ([FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
        {
            var said = new SayMovingThingsRequest();
            foreach (var key in form["thing"].OfType<string>().Distinct())
            {
                if (key.Split('/', 2) is not [var part, var id]) continue;
                var way = Enum.TryParse<Way>(form["way/" + key], out var chosen) && Enum.IsDefined(chosen) ? chosen : form.ContainsKey("rest") ? Way.Comes : Way.Unspecified;
                if (way != Way.Unspecified) said.Said.Add(new SaidOfThing { Part = part, Id = id, Way = way });
            }

            var (room, next) = (Uri.EscapeDataString(form["room"].ToString()), Uri.EscapeDataString(form["next"].ToString()));
            return await PressAsync($"{Things}?room={room}", $"{Things}?said=saved&room={next}", () => api.SayMovingThingsAsync(said, ct));
        }).RequireAuthorization(Policies.Adult);
        app.MapPost(MovingJobs.Page + "/start", ([FromForm] IFormCollection form, HomeClient api, CancellationToken ct) =>
            PressAsync(MovingJobs.Page, MovingJobs.Page, () => api.AddMovingStartersAsync(form["key"].OfType<string>(), ct))).RequireAuthorization(Policies.Adult);
        app.MapPost(MovingJobs.Page + "/save", ([FromForm] string? id, [FromForm] string? name, [FromForm] string? note, [FromForm] string? day, [FromForm] string? person, [FromForm] bool? tell, HomeClient api, CancellationToken ct) =>
            PressAsync(MovingJobs.Page, MovingJobs.Page, () => api.SaveMovingJobAsync(new()
            {
                Id = id ?? "", Name = name ?? "", Note = note ?? "", Day = day ?? "", PersonId = person ?? "", Kind = tell == true ? MovingJobKind.Tell : MovingJobKind.Do,
            }, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost(MovingJobs.Page + "/finish", ([FromForm] string id, [FromForm] bool done, HomeClient api, CancellationToken ct) =>
            PressAsync(MovingJobs.Page, MovingJobs.Page, () => api.FinishMovingJobAsync(id, done, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost(MovingJobs.Page + "/remove", ([FromForm] string id, HomeClient api, CancellationToken ct) =>
            PressAsync(MovingJobs.Page, MovingJobs.Page, () => api.DeleteMovingJobAsync(id, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost("/moving/switch", ([FromForm] string id, [FromForm] string to, HomeClient api, CancellationToken ct) => PressAsync(Preview, Page, () => api.SwitchMoveAsync(id, to, ct))).RequireAuthorization(Policies.Adult);
        app.MapPost("/moving/take-back", ([FromForm] string id, HomeClient api, CancellationToken ct) => PressAsync(Page, Page + "?said=back", () => api.TakeBackMoveAsync(id, ct))).RequireAuthorization(Policies.Adult);
    }

    private static async Task<IResult> PressAsync(string from, string then, Func<Task> press)
    {
        try
        {
            await press();
            return Results.LocalRedirect(then);
        }
        catch (ApiValidationException ex)
        {
            return Results.LocalRedirect(from + (from.Contains('?', StringComparison.Ordinal) ? "&error=" : "?error=") + Uri.EscapeDataString(ex.Message));
        }
    }
}
