using Foyer.Host.Home;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.Assistants;

/// <summary>The forms on /assistants. Each is another client of the API.</summary>
internal static class AssistantEndpoints
{
    public static void MapAssistantEndpoints(this WebApplication app)
    {
        app.MapPost("/assistants/answer", async ([FromForm] string id, [FromForm] string? answer, [FromForm] int? hours, HomeClient api, CancellationToken ct) =>
        {
            var said = "";
            try
            {
                // Anything but one of the two kinds of yes is a no.
                await api.AnswerAssistantAsync(id, answer is "yes" or "look", answer == "look", hours ?? 1, ct);
            }
            catch (Exception e) when (e is ApiValidationException or ApiNotFoundException)
            {
                said = "?gone=1";
            }

            return Results.LocalRedirect("/assistants" + said);
        }).RequireAuthorization(Policies.Member);

        app.MapPost("/assistants/remove", async ([FromForm] string id, [FromForm] string? part, HomeClient api, CancellationToken ct) =>
        {
            await api.RemoveAssistantAsync(id, part ?? "", ct);
            return Results.LocalRedirect("/assistants");
        }).RequireAuthorization(Policies.Member).WithMetadata(new OnlyReadsAttribute("Who may look is never kept from them."));
    }
}
