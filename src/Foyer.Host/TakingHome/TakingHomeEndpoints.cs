using System.Globalization;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Microsoft.AspNetCore.Mvc;

namespace Foyer.Host.TakingHome;

/// <summary>The page's presses, and the file itself: the one thing of this that transcoding can't carry (ARCH-010).</summary>
internal static class TakingHomeEndpoints
{
    public const string Page = "/settings/export", File = "/settings/export/file";

    public static void MapTakingHomeEndpoints(this WebApplication app)
    {
        app.MapPost(Page + "/start", ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) => PressAsync(() => api.StartHomeExportAsync(ct))).RequireAuthorization(Policies.Adult).WithMetadata(new ClosingHome.WhileClosedAttribute());
        app.MapPost(Page + "/delete", ([FromForm] IFormCollection _, HomeClient api, CancellationToken ct) => PressAsync(() => api.DeleteHomeExportAsync(ct))).RequireAuthorization(Policies.Adult).WithMetadata(new ClosingHome.WhileClosedAttribute());
        app.MapGet(File, async (HttpContext http, HomeDbContext db, HomeExports exports, PersonDirectory people, PartsStore parts, ModuleSet modules, [FromKeyedServices(ModuleSet.Home)] IFiles files, CancellationToken ct) =>
        {
            // An assistant speaks as its person, and is never given this.
            if (http.User.IsAssistant()) return Results.NotFound();
            var me = await TakingHomeGrpcService.MeAsync(people, http.User, ct);
            if (await TakingHomeGrpcService.LastAsync(db, me, ct) is not { State: HomeExportEntity.Ready } export) return Results.NotFound();
            // What they've been let out of since they asked isn't theirs to take.
            var (open, _) = await TakingHomeGrpcService.OpenAsync(parts, modules, http.User, ct);
            if (export.Parts.Except(open.Select(m => m.Id)).Any() || await files.OpenAsync(HomeExports.FileOf(export.Id), ct) is not { } file) return Results.NotFound();
            http.Response.RegisterForDisposeAsync(file);
            http.Response.ContentLength = file.Size;
            return Results.Stream(file.Content, "application/zip", string.Create(CultureInfo.InvariantCulture, $"foyer-{export.DoneAt:yyyy-MM-dd}.zip"));
        }).RequireAuthorization(Policies.Adult).WithMetadata(new ClosingHome.WhileClosedAttribute());
    }

    private static async Task<IResult> PressAsync(Func<Task> press)
    {
        try
        {
            await press();
            return Results.LocalRedirect(Page);
        }
        catch (ApiValidationException e)
        {
            return Results.LocalRedirect($"{Page}?error={Uri.EscapeDataString(e.Message)}");
        }
    }
}
