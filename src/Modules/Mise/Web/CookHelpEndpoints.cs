using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Mise.Contracts.Cooking.V1;
using Mise.Server.Auth;
using Mise.Server.Web.Components.Cooking.Session;

namespace Mise.Server.Web;

/// <summary>
/// What's typed and not sent, across the page loads there are without JavaScript. Never in an address, which ends up in logs and in the browser's history: an encrypted cookie for these pages alone, gone in ten minutes.
/// </summary>
internal sealed class CookHelpTyped(IDataProtectionProvider keys)
{
    private const string Name = "mise-cook-question";
    private readonly ITimeLimitedDataProtector secret = keys.CreateProtector("mise.cook-help.typed.v1").ToTimeLimitedDataProtector();

    public string Read(HttpRequest request, string session)
    {
        try
        {
            return request.Cookies.TryGetValue(Name, out var kept) && secret.Unprotect(kept).Split('\n', 2) is [var of, var text] && of == session ? text : "";
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return "";
        }
    }

    public void Keep(HttpContext http, string session, string text)
    {
        var options = new CookieOptions { HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/mise/cook/sessions", IsEssential = true };
        if (text.Length == 0)
        {
            http.Response.Cookies.Delete(Name, options);
            return;
        }

        options.MaxAge = TimeSpan.FromMinutes(10);
        http.Response.Cookies.Append(Name, secret.Protect($"{session}\n{text}", options.MaxAge.Value), options);
    }
}

/// <summary>
/// The sheet for asking Lumen about a step (ADR-0012). Each post is answered with 303 to the page, or for htmx with the sheet as it now is. The API checks everything again.
/// </summary>
internal static class CookHelpEndpoints
{
    public static void MapCookHelpEndpoints(this IEndpointRouteBuilder app)
    {
        var help = app.MapGroup("/cook/sessions/{id}/help").RequireAuthorization(MisePolicies.CookHelp);

        help.MapGet("/_sheet", async Task<IResult> (string id, int? step, HttpContext http, MiseApiClient api) => await LoadAsync(api, id, step ?? 0, null, "", null, http.RequestAborted) is { } model
            ? new RazorComponentResult<CookHelpSheet>(new { Model = model }) : Results.NotFound());
        help.MapGet("/_body", async Task<IResult> (string id, int? step, string? view, HttpContext http, MiseApiClient api) => await LoadAsync(api, id, step ?? 0, view, "", null, http.RequestAborted) is { } model
            ? new RazorComponentResult<CookHelpBody>(new { Model = model }) : Results.NotFound());

        // Only ever to whoever took it, and kept nowhere: not by the browser, the service worker or anything between.
        help.MapGet("/photo/{photo}", async Task<IResult> (string photo, HttpContext http, MiseApiClient api) =>
        {
            if (await api.GetCookPhotoFileAsync(photo, http.RequestAborted) is not { } file) return Results.NotFound();
            http.Response.Headers.ContentSecurityPolicy = GivenFile.Policy;
            http.Response.Headers.CacheControl = "no-store, private";
            http.Response.Headers.ContentDisposition = "inline; filename=\"photo.jpg\"";
            return Results.Bytes(file, "image/jpeg");
        });

        // One form for both: a photo that's been chosen is looked at first, and words alone are asked. A photo stays in memory on its way in, never in a file.
        Post(help.MapPost("/ask", (string id, IFormCollection form, HttpContext http) => ActAsync(http, id, form, async (api, text, ct) =>
        {
            if (form.Files.FirstOrDefault(f => f.Name == "photo" && f.Length > 0) is { } file)
            {
                using var content = new MemoryStream((int)file.Length);
                await file.CopyToAsync(content, ct);
                await api.AddCookPhotoAsync(id, content.ToArray(), ct);
                return new(CookHelpView.Photo, text);
            }

            await api.AskCookHelpAsync(id, StepOf(form), text, form["photoId"].FirstOrDefault() ?? "", ct);
            return new(CookHelpView.Talk, "");
        }))).WithFormOptions(memoryBufferThreshold: MiseSettings.CookPhotoFile.Most + (1 << 20), multipartBodyLengthLimit: MiseSettings.CookPhotoFile.Most + (1 << 20));

        Post(help.MapPost("/photo/remove", (string id, IFormCollection form, HttpContext http) => ActAsync(http, id, form, async (api, text, ct) =>
        {
            if (form["photoId"].FirstOrDefault() is { Length: > 0 } photo) await api.DeleteCookPhotoAsync(photo, ct);
            return new(CookHelpView.Talk, text);
        })));

        Post(help.MapPost("/sent", (string id, IFormCollection form, HttpContext http) => ActAsync(http, id, form, (_, text, _) => Task.FromResult(new Then(CookHelpView.Sent, text)))));

        Post(help.MapPost("/back", (string id, IFormCollection form, HttpContext http) => ActAsync(http, id, form, (_, text, _) => Task.FromResult(new Then(CookHelpView.Photo, text)))));

        Post(help.MapPost("/drafts/{draft}", (string id, string draft, IFormCollection form, HttpContext http) => ActAsync(http, id, form, async (api, text, ct) =>
        {
            await api.AnswerCookDraftAsync(draft, form["accept"].FirstOrDefault() == "true", ct);
            return new(CookHelpView.Talk, text);
        })));
    }

    /// <summary>What's shown once it's done, and what's still typed.</summary>
    private sealed record Then(CookHelpView View, string Text);

    private static RouteHandlerBuilder Post(RouteHandlerBuilder of) => of.WithMetadata(new RequireAntiforgeryTokenAttribute());

    private static int StepOf(IFormCollection form) => int.TryParse(form["step"].FirstOrDefault(), out var n) && n > 0 ? n : 0;

    /// <summary>The sheet as it is now; null for no such cook.</summary>
    internal static async Task<CookHelpModel?> LoadAsync(MiseApiClient api, string id, int step, string? view, string text, string? error, CancellationToken ct)
    {
        if (await api.GetCookSessionAsync(id, ct) is not { } session || await api.GetCookHelpAsync(id, ct) is not { } help) return null;
        if (session.Plan.Steps.All(s => s.Number != step)) step = 0;
        var model = new CookHelpModel(help, session, CookHelpModel.ViewOf(view, help), step, text, error);
        if (model.View != CookHelpView.Sent || !help.CanAsk) return model;
        try
        {
            return model with { Preview = await api.PreviewCookQuestionAsync(id, step, help.Photo is null && text.Length == 0 ? CookHelpModel.Usual : help.Photo is null ? text : model.BesidePhoto, help.Photo?.Id ?? "", ct) };
        }
        catch (ApiValidationException e)
        {
            return model with { Error = Words(e) };
        }
    }

    private static async Task<IResult> ActAsync(HttpContext http, string id, IFormCollection form, Func<MiseApiClient, string, CancellationToken, Task<Then>> act)
    {
        var (api, typed, ct) = (http.RequestServices.GetRequiredService<MiseApiClient>(), http.RequestServices.GetRequiredService<CookHelpTyped>(), http.RequestAborted);
        var (step, text) = (StepOf(form), (form["text"].FirstOrDefault() ?? "").Trim());
        if (text.Length > 1000) text = text[..1000];
        Then then;
        string? error = null;
        try
        {
            then = await act(api, text, ct);
        }
        catch (ApiValidationException e)
        {
            // Where they were, with what they'd typed. A photo beside it is still there.
            (then, error) = (new(form["photoId"].FirstOrDefault() is { Length: > 0 } ? CookHelpView.Photo : CookHelpView.Talk, text), Words(e));
        }
        catch (ApiForbiddenException)
        {
            (then, error) = (new(CookHelpView.Talk, text), "Ask an adult to do that.");
        }
        catch (ApiNotFoundException)
        {
            (then, error) = (new(CookHelpView.Talk, text), "That isn't there any more.");
        }

        var view = then.View.ToString();
        if (!CookEndpoints.IsHtmx(http))
        {
            typed.Keep(http, id, then.Text);
            return CookEndpoints.SeeOther(http, CookHelpModel.UrlOf($"/mise/cook/sessions/{Uri.EscapeDataString(id)}/help", step, then.View) + (error is null ? "" : $"&error={Uri.EscapeDataString(error)}"));
        }

        if (await LoadAsync(api, id, step, view, then.Text, error, ct) is not { } model) return Results.NotFound();
        return http.Request.Headers["HX-Target"] == "panel-host" ? new RazorComponentResult<CookHelpSheet>(new { Model = model }) : new RazorComponentResult<CookHelpBody>(new { Model = model });
    }

    private static string Words(ApiValidationException e) => (e.Fields.Count > 0 ? string.Join(' ', e.Fields.Values) : e.Message) is var said && said.Length > 300 ? said[..300] : said;
}
