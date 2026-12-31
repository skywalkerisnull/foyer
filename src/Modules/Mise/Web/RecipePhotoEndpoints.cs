using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Auth;
using Mise.Server.Recipes;
using Mise.Server.Web.Components.Recipes;

namespace Mise.Server.Web;

/// <summary>
/// A recipe's photos (ADR-0015): the pictures themselves, and the forms that add, change and remove them. Each post is answered with 303 to where the person was; for htmx, with cook mode as it now is, or a
/// redirect it follows. The API checks everything again.
/// </summary>
internal static class RecipePhotoEndpoints
{
    /// <summary>The most a posted form with one is read at. A photo stays in memory on its way in: a container's disk is read-only.</summary>
    public const int MostForm = (20 << 20) + (1 << 20);

    public static void MapRecipePhotoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/recipe-photos/{photo:guid}/{size:regex(^(small|large)$)}", async Task<IResult> (Guid photo, string size, HttpContext http, MiseApiClient api) =>
        {
            var (file, answer) = await api.OpenRecipePhotoFileAsync(photo.ToString(), size == "small" ? RecipePhotoSize.Small : RecipePhotoSize.Large, http.RequestAborted);
            if (file is null) return Results.StatusCode((int)answer);
            http.Response.RegisterForDisposeAsync(file);
            RecipePhotoFile.Say(http.Response.Headers);
            return Results.Stream(file.Content, RecipePhotoFile.Type);
        }).RequireAuthorization(MisePolicies.Member);

        app.MapGet("/recipes/{id}/photos/_add", async Task<IResult> (string id, int? step, string? back, MiseApiClient api, CancellationToken ct) => await api.GetRecipeAsync(id, ct) is { } recipe
            ? new RazorComponentResult<PhotoAddPanel>(new { Recipe = recipe, Step = StepOf(recipe, step), Back = PhotoLinks.Back(id, back) }) : Results.NotFound()).RequireAuthorization(MisePolicies.Recipes);

        app.MapGet("/recipes/{id}/photos/_photo/{photo}", async Task<IResult> (string id, string photo, string? back, HttpContext http, MiseApiClient api, CancellationToken ct) =>
            await api.GetRecipeAsync(id, ct) is { } recipe && recipe.Photos.FirstOrDefault(p => p.Id == photo) is { } found
                ? new RazorComponentResult<PhotoPanel>(new { Recipe = recipe, Photo = found, CanChange = MayChange(http, id, back) }) : Results.NotFound()).RequireAuthorization(MisePolicies.Member);

        Post(app.MapPost("/recipes/{id}/photos", async Task<IResult> (string id, IFormCollection form, HttpContext http, MiseApiClient api, CancellationToken ct) =>
        {
            var back = PhotoLinks.Back(id, form["back"].FirstOrDefault());
            var step = int.TryParse(form["step"].FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            var caption = form["caption"].FirstOrDefault() ?? "";
            var error = await TryAsync(async () => await api.AddRecipePhotoAsync(id, step, caption, form["photoId"].FirstOrDefault() ?? "", await ReadAsync(form.Files.FirstOrDefault(f => f.Name == "photo" && f.Length > 0), ct), ct));
            if (error is null) return await DoneAsync(http, back);
            if (!CookEndpoints.IsHtmx(http)) return CookEndpoints.SeeOther(http, $"{PhotoLinks.Add(id, step, back)}&error={Uri.EscapeDataString(error)}");
            return await api.GetRecipeAsync(id, ct) is { } recipe
                ? new RazorComponentResult<PhotoAddPanel>(new { Recipe = recipe, Step = StepOf(recipe, step), Back = back, Caption = caption, Error = error }) : Results.NotFound();
        })).WithFormOptions(memoryBufferThreshold: MostForm, multipartBodyLengthLimit: MostForm);

        Post(app.MapPost("/recipes/{id}/photos/{photo:guid}", (string id, Guid photo, IFormCollection form, HttpContext http, MiseApiClient api, CancellationToken ct) => ChangeAsync(http, id, photo, () =>
            api.UpdateRecipePhotoAsync(photo.ToString(), int.TryParse(form["step"].FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null, form["caption"].FirstOrDefault(), ct))));

        // Only the first of the dish is ever the main one, so putting it first is choosing it.
        Post(app.MapPost("/recipes/{id}/photos/{photo:guid}/main", (string id, Guid photo, IFormCollection _, HttpContext http, MiseApiClient api, CancellationToken ct) => ChangeAsync(http, id, photo, () =>
            api.OrderRecipePhotosAsync(id, [photo.ToString()], ct))));

        // Asked first, on the photo's own page or sheet.
        Post(app.MapPost("/recipes/{id}/photos/{photo:guid}/delete", (string id, Guid photo, IFormCollection form, HttpContext http, MiseApiClient api, CancellationToken ct) => ChangeAsync(http, id, photo, () =>
            form["confirm"].FirstOrDefault() == "yes" ? api.DeleteRecipePhotoAsync(photo.ToString(), ct) : throw new ApiValidationException("Say that you want it removed.", new Dictionary<string, string>()))));
    }

    /// <summary>What was in a file box; nothing at all when it was empty, which the API has words for.</summary>
    internal static async Task<byte[]> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null) return [];
        using var content = new MemoryStream((int)file.Length);
        await file.CopyToAsync(content, ct);
        return content.ToArray();
    }

    /// <summary>What's wrong, in words for whoever pressed it; null when it's done.</summary>
    internal static async Task<string?> TryAsync(Func<Task> act)
    {
        try
        {
            await act();
            return null;
        }
        catch (ApiValidationException e)
        {
            var words = e.Fields.Count > 0 ? string.Join(" ", e.Fields.Values) : e.Message;
            return words.Length > 300 ? words[..300] : words;
        }
        catch (ApiNotFoundException)
        {
            return "That isn't there any more. Have another look at the recipe.";
        }
    }

    /// <summary>From cook mode a photo is only looked at: changing it is for the recipe's own page.</summary>
    internal static bool MayChange(HttpContext http, string id, string? back) => http.User.May(MisePolicies.Recipes) && PhotoLinks.CookOf(PhotoLinks.Back(id, back)) is null;

    /// <summary>The step a new one is of, if the recipe still has it.</summary>
    internal static int StepOf(Recipe recipe, int? asked) => asked is > 0 and var n && n <= recipe.Method.Count ? n : 0;

    private static RouteHandlerBuilder Post(RouteHandlerBuilder of) => of.RequireAuthorization(MisePolicies.Recipes).WithMetadata(new RequireAntiforgeryTokenAttribute());

    private static async Task<IResult> ChangeAsync(HttpContext http, string id, Guid photo, Func<Task> act) => await TryAsync(act) is not { } error ? await DoneAsync(http, PhotoLinks.Back(id, null))
        : CookEndpoints.Go(http, $"/mise/recipes/{Uri.EscapeDataString(id)}/photos/{photo}?error={Uri.EscapeDataString(error)}");

    /// <summary>Back where they were. In cook mode the page stays, with its timers and what's been typed: the live part is drawn again and photos.js closes the sheet.</summary>
    private static async Task<IResult> DoneAsync(HttpContext http, string back)
    {
        if (!CookEndpoints.IsHtmx(http) || PhotoLinks.CookOf(back) is not { } cook) return CookEndpoints.Go(http, back);
        http.Response.Headers["HX-Retarget"] = "#cook-live";
        http.Response.Headers["HX-Reswap"] = "outerHTML";
        http.Response.Headers["HX-Trigger-After-Swap"] = "mise-photo-kept";
        var at = CookSessionModel.ParseBack(cook, back);
        return await CookEndpoints.AnswerAsync(http, cook, at, at, null);
    }
}
