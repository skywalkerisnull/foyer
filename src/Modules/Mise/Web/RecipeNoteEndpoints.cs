using Microsoft.AspNetCore.Antiforgery;
using Mise.Server.Auth;

namespace Mise.Server.Web;

/// <summary>The forms for a recipe's notes and the changes from them (Mise's ADR-0020). Each is answered with 303 to where the person was. The API checks everything again.</summary>
internal static class RecipeNoteEndpoints
{
    public static void MapRecipeNoteEndpoints(this IEndpointRouteBuilder app)
    {
        Post(app, "/recipes/{id}/notes", MisePolicies.Member, async (id, form, http, api, ct) =>
        {
            var of = form["recipe"].FirstOrDefault() is { Length: > 0 } chosen ? chosen : id;
            var error = await RecipePhotoEndpoints.TryAsync(() => api.AddRecipeNoteAsync(of, form["text"].FirstOrDefault() ?? "", form["session"].FirstOrDefault(), ct));
            // One that waited on a phone stays there, with its words, until there's room for it.
            return error is not null && CookEndpoints.IsSentLater(http) ? CookEndpoints.SeeOther(http, With(NextTime.RecipeUrl(of), "error", error) + "&keep=1") : Back(http, id, form, error);
        });
        Post(app, "/recipe-notes/{id}/clear", MisePolicies.Member, async (id, form, http, api, ct) => Back(http, Recipe(form), form, await GoneAsync(() => api.ClearRecipeNoteAsync(id, ct))));
        Post(app, "/recipes/{id}/notes/suggest", MisePolicies.Recipes, async (id, form, http, api, ct) =>
        {
            var changes = "";
            var error = await RecipePhotoEndpoints.TryAsync(async () => changes = (await api.SuggestRecipeChangesAsync(id, ct)).Id);
            return error is null ? CookEndpoints.SeeOther(http, NextTime.ChangesUrl(changes)) : Back(http, id, form, error);
        });
        Post(app, "/recipe-changes/{id}/apply", MisePolicies.Recipes, async (id, form, http, api, ct) =>
        {
            var numbers = form["change"].Select(c => int.TryParse(c, out var n) ? n : 0).Where(n => n > 0).ToList();
            var error = await RecipePhotoEndpoints.TryAsync(() => api.ApplyRecipeChangesAsync(id, numbers, ct));
            // One from a cook was answered where it was offered; the others on their own page.
            return form.ContainsKey("back") ? Back(http, Recipe(form), form, error) : CookEndpoints.SeeOther(http, With(NextTime.ChangesUrl(id), "error", error));
        });
        Post(app, "/recipe-changes/{id}/drop", MisePolicies.Recipes, async (id, form, http, api, ct) => Back(http, Recipe(form), form, await GoneAsync(() => api.DropRecipeChangesAsync(id, ct))));
        Post(app, "/recipe-changes/{id}/putBack", MisePolicies.Recipes, async (id, form, http, api, ct) =>
            CookEndpoints.SeeOther(http, With(NextTime.ChangesUrl(id), "error", await RecipePhotoEndpoints.TryAsync(() => api.PutBackRecipeChangesAsync(id, ct)))));
    }

    private delegate Task<IResult> Act(string id, IFormCollection form, HttpContext http, MiseApiClient api, CancellationToken ct);

    private static void Post(IEndpointRouteBuilder app, string at, string policy, Act act) =>
        app.MapPost(at, (string id, IFormCollection form, HttpContext http, MiseApiClient api, CancellationToken ct) => act(id, form, http, api, ct)).RequireAuthorization(policy).WithMetadata(new RequireAntiforgeryTokenAttribute());

    private static string Recipe(IFormCollection form) => form["recipe"].FirstOrDefault() ?? "";

    /// <summary>To the Cook tab when that's where they were, else the recipe.</summary>
    private static IResult Back(HttpContext http, string recipe, IFormCollection form, string? error) =>
        CookEndpoints.SeeOther(http, With(PhotoLinks.Back(recipe, form["back"].FirstOrDefault()), "noteError", error) + "#next-time");

    private static string With(string url, string name, string? value) => value is null ? url : $"{url}{(url.Contains('?') ? '&' : '?')}{name}={Uri.EscapeDataString(value)}";

    /// <summary>Gone already is what was wanted.</summary>
    private static Task<string?> GoneAsync(Func<Task> act) => RecipePhotoEndpoints.TryAsync(async () =>
    {
        try { await act(); }
        catch (ApiNotFoundException) { return; }
    });
}
