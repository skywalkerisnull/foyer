using Microsoft.AspNetCore.Mvc;

namespace Prospera.Server.Web;

/// <summary>The forms of what is under the avatar: choosing who you are, and people.</summary>
internal static class SetupForms
{
    public static void MapSetupForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/choose/link", "/prospera/choose", async (HttpContext context, [FromForm(Name = "person_id")] string? personId,
            [FromForm(Name = "new_display_name")] string? newName, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.LinkMeAsync(personId == "new" ? new() { NewDisplayName = newName ?? "" } : new() { PersonId = NotEmpty("person_id", personId, "Choose who you are.") }, ct);
            return Results.Redirect(LocalUrl.Safe(context.Request.Query["return"]));
        }, changes: false).WithMetadata(new ChoosesPersonAttribute());

        app.MapForm("/prospera/people/add", "/prospera/people", async (HttpContext context, [FromForm(Name = "display_name")] string? name, ProsperaApiClient api, CancellationToken ct) =>
        {
            var added = await api.CreatePersonAsync(new() { DisplayName = name ?? "" }, ct);
            context.Say($"Added {added.DisplayName}");
        });

        app.MapForm("/prospera/people/{id}/rename", "/prospera/people", (string id, [FromForm(Name = "display_name")] string? name, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.RenamePersonAsync(new() { Id = id, DisplayName = name ?? "", Version = version }, ct));

        app.MapForm("/prospera/people/{id}/unlink", "/prospera/people", (string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.UnlinkPersonAsync(new() { Id = id, Version = version }, ct));

        app.MapForm("/prospera/people/{id}/delete", "/prospera/people", (string id, ProsperaApiClient api, CancellationToken ct) => api.DeletePersonAsync(id, ct));
    }

    private static string NotEmpty(string field, string? value, string message) =>
        string.IsNullOrWhiteSpace(value) ? throw new ApiValidationException(message, new Dictionary<string, string> { [field] = message }) : value;
}
