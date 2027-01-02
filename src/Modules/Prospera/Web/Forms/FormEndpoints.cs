using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http.HttpResults;
using Prospera.Server.Auth;

namespace Prospera.Server.Web;

/// <summary>The one way to handle a form post. "Forms" in CLAUDE.md shows how to use it.</summary>
internal static class FormEndpoints
{
    /// <summary>
    /// Maps a form's post. The handler calls the API; when that works, the browser goes back to the page, or gets what the
    /// handler returns (an htmx fragment, or a redirect elsewhere). When the API refuses, the page is shown again with the
    /// form open, what was typed, and what is wrong. Forged posts are refused, with form parameters or without. A form that is sent twice is
    /// done once (<see cref="SentForms"/>).
    /// </summary>
    /// <param name="app">Prospera's own routes, which begin with its first piece already.</param>
    /// <param name="pattern">The form's whole address. Its parameters include those of the page.</param>
    /// <param name="page">The <c>@page</c> address of the page the form is on, exactly as written there.</param>
    /// <param name="handler">A minimal API handler. It may throw the <c>Api…Exception</c>s, which are what refuses the form.</param>
    /// <param name="changes">Not for a form that only asks, or says something of the person's own: anyone who may open Prospera can send it.</param>
    public static RouteHandlerBuilder MapForm(this IEndpointRouteBuilder app, string pattern, string page, Delegate handler, bool changes = true)
    {
        if (!AppPages.Exists(page)) throw new ArgumentException($"No page has the address {page}.", nameof(page));
        var metadata = new FormPageMetadata(page);
        // After a refusal the browser shows the form's address: opening it again goes to the page. A form in a panel has a page of its
        // own at that address, which is also what a refusal shows.
        if (!AppPages.AnyAt(pattern)) app.MapGet(ProsperaAddress.Within(pattern), (HttpContext context) => Results.Redirect(FormPage.Of(context))).WithMetadata(metadata);
        var form = app.MapPost(ProsperaAddress.Within(pattern), handler);
        if (changes) form.RequireAuthorization(ProsperaPolicies.Change);
        else form.WithMetadata(new OnlyReadsAttribute("It looks or works something out, or the API says no."));
        return form
            .WithMetadata(metadata, new RequireAntiforgeryTokenAttribute())
            .AddEndpointFilter(LinkedPerson.RequireAsync)
            .AddEndpointFilter((invocation, next) => RunAsync(invocation, next, changes))
            .WithOrder(-1); // before the page at the same address, which would take a post too
    }

    /// <summary>
    /// Says what was done, once, over the page that a form in a panel goes back to. For words that depend on what was typed: otherwise
    /// give the form its <c>Said</c>. Without scripts the page itself shows what changed.
    /// </summary>
    public static void Say(this HttpContext context, string done)
    {
        if (context.Request.IsFromPanel()) context.Response.Headers["X-Prospera-Said"] = Uri.EscapeDataString(done);
    }

    /// <summary>For a handler to return: the form's page, shown from this post. The page reads what was sent from the request.</summary>
    public static IResult ShowPage() => new PageAgain(StatusCodes.Status200OK);

    private static async ValueTask<object?> RunAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next, bool changes)
    {
        var context = invocation.HttpContext;
        if (context.Features.Get<IAntiforgeryValidationFeature>() is not { IsValid: true }) return Results.BadRequest();
        using var sent = changes ? await context.RequestServices.GetRequiredService<SentForms>().ClaimAsync(context) : null;
        if (sent is { IsUnsure: true })
        {
            return await RefuseAsync(StatusCodes.Status409Conflict, "Something went wrong while this was being saved, so it may be saved already. Look for it first. If it isn't there, send this again.");
        }

        if (sent is { Answer: { } before }) return AnswerAgain(before);
        try
        {
            var result = sent is null ? await next(invocation) : await DoAsync(sent);
            var then = result is null or EmptyHttpResult ? FormPage.Of(context) : (result as RedirectHttpResult)?.Url;
            if (then is null) return result;
            if (!context.Request.IsFromPanel()) return result is RedirectHttpResult ? result : Results.Redirect(then);
            // js/panel.js closes the panel, or shows it again, and brings the page under it up to date.
            context.Response.Headers["X-Prospera-Then"] = then;
            return Results.NoContent();
        }
        catch (ApiValidationException ex)
        {
            return await RefuseAsync(StatusCodes.Status422UnprocessableEntity, ex.Fields.Count > 0 ? "That wasn't saved. Fix this first:" : ex.Message, ex.Fields);
        }
        catch (ApiPreconditionException ex)
        {
            return await RefuseAsync(StatusCodes.Status422UnprocessableEntity, ex.Message);
        }
        catch (ApiStaleException)
        {
            return await RefuseAsync(StatusCodes.Status409Conflict, "This changed since you opened it, so nothing was saved. Check it, then try again.");
        }
        catch (ApiNotFoundException)
        {
            return await RefuseAsync(StatusCodes.Status409Conflict, "That is no longer here, so nothing was saved.", gone: true);
        }

        // Seen through once it is begun, though whoever sent it may have gone: only then is it known whether it was done.
        async Task<object?> DoAsync(SentClaim sent)
        {
            context.RequestAborted = CancellationToken.None;
            for (var i = 0; i < invocation.Arguments.Count; i++) if (invocation.Arguments[i] is CancellationToken) invocation.Arguments[i] = CancellationToken.None;
            object? result;
            try
            {
                result = await next(invocation);
            }
            catch (Exception ex)
            {
                // Without an answer from the API it may have been done all the same, and of two writes the first may have been.
                var isPart = invocation.Arguments.OfType<ProsperaApiClient>().Any(a => a.HasWritten);
                if (!isPart && ex is not (HttpRequestException { StatusCode: null } or OperationCanceledException)) await sent.ForgetAsync();
                throw;
            }

            // The form's page shown again has only asked for more.
            if (result is PageAgain) await sent.ForgetAsync();
            else await sent.DoneAsync(new((result as RedirectHttpResult)?.Url, context.Response.Headers["HX-Redirect"]));
            return result;
        }

        IResult AnswerAgain(SentAnswer before)
        {
            var headers = context.Response.Headers;
            if (!context.Request.IsFromPanel()) SavedAlready.TellNextPage(context);
            if (before.Go is not null)
            {
                headers["HX-Redirect"] = before.Go;
                return Results.Ok();
            }

            var then = SavedAlready.Without(before.Then ?? FormPage.Of(context));
            if (!context.Request.IsFromPanel()) return Results.Redirect(then);
            context.Say(SavedAlready.Words);
            headers["X-Prospera-Then"] = then;
            return Results.NoContent();
        }

        async Task<IResult> RefuseAsync(int status, string message, IReadOnlyDictionary<string, string>? errors = null, bool gone = false)
        {
            var values = await context.Request.ReadFormAsync(context.RequestAborted);
            context.RequestServices.GetRequiredService<PageState>().Refused =
                new RefusedForm(context.Request.Path, values, message, errors ?? new Dictionary<string, string>());
            if (errors is not { Count: > 0 } && context.Request.IsHtmx() && !context.Request.IsFromPanel())
            {
                // The message is at the top of the page, and the form may be gone from it: htmx swaps the whole page.
                context.Response.Headers["HX-Retarget"] = "#main";
                context.Response.Headers["HX-Reselect"] = "#main";
                context.Response.Headers["HX-Reswap"] = "outerHTML";
            }

            return new PageAgain(status, gone);
        }
    }

    /// <summary>
    /// Answers a form's post with its page, rendered as if it had been opened: the one at the form's own address, or else the one it
    /// says it is on. What a panel was about may be <paramref name="gone"/>, and the panel with it: then the page behind it shows.
    /// </summary>
    private sealed class PageAgain(int status, bool gone = false) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            var form = (RouteEndpoint)context.GetEndpoint()!;
            var behind = form.Metadata.GetRequiredMetadata<FormPageMetadata>().Page;
            var pages = context.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<ComponentTypeMetadata>() is not null).ToList();
            var own = gone && form.RoutePattern.Parameters.Count > 0 ? null : pages.Find(e => FormPage.IsSame(e.RoutePattern.RawText, form.RoutePattern.RawText));
            var page = own ?? pages.First(e => e.RoutePattern.RawText == behind);
            var template = page.RoutePattern.RawText!;
            var values = context.Request.RouteValues;
            context.Request.Method = HttpMethods.Get;
            context.Request.Path = FormPage.PathOf(template, values);
            // Only the page's own parameters: a component refuses any other.
            context.Request.RouteValues = new RouteValueDictionary(FormPage.ParametersOf(template).ToDictionary(p => p, p => values[p]));
            context.SetEndpoint(page);
            context.Response.StatusCode = status;
            return page.RequestDelegate!(context);
        }
    }
}
