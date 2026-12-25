using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Prospera.Server.Web;

/// <summary>The one way to handle a form post. "Forms" in CLAUDE.md shows how to use it.</summary>
internal static class FormEndpoints
{
    /// <summary>
    /// Maps a form's post. The handler calls the API; when that works, the browser goes back to the page, or gets what the
    /// handler returns (an htmx fragment, or a redirect elsewhere). When the API refuses, the page is shown again with the
    /// form open, what was typed, and what is wrong. Forged posts are refused, with form parameters or without.
    /// </summary>
    /// <param name="app">Where to map it.</param>
    /// <param name="pattern">The form's address. Its parameters include those of the page.</param>
    /// <param name="page">The <c>@page</c> address of the page the form is on, exactly as written there.</param>
    /// <param name="handler">A minimal API handler. It may throw the <c>Api…Exception</c>s, which are what refuses the form.</param>
    public static RouteHandlerBuilder MapForm(this IEndpointRouteBuilder app, string pattern, string page, Delegate handler)
    {
        if (!AppPages.Exists(page)) throw new ArgumentException($"No page has the address {page}.", nameof(page));
        var metadata = new FormPageMetadata(page);
        // After a refusal the browser shows the form's address: opening it again goes to the page.
        app.MapGet(pattern, (HttpContext context) => Results.Redirect(FormPage.Of(context))).WithMetadata(metadata);
        return app.MapPost(pattern, handler)
            .WithMetadata(metadata, new RequireAntiforgeryTokenAttribute())
            .AddEndpointFilter(RunAsync);
    }

    /// <summary>For a handler to return: the form's page, shown from this post. The page reads what was sent from the request.</summary>
    public static IResult ShowPage() => new PageAgain(StatusCodes.Status200OK);

    private static async ValueTask<object?> RunAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (context.Features.Get<IAntiforgeryValidationFeature>() is not { IsValid: true }) return Results.BadRequest();
        try
        {
            var result = await next(invocation);
            return result is null or EmptyHttpResult ? Results.Redirect(FormPage.Of(context)) : result;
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
            return await RefuseAsync(StatusCodes.Status409Conflict, "That is no longer here, so nothing was saved.");
        }

        async Task<IResult> RefuseAsync(int status, string message, IReadOnlyDictionary<string, string>? errors = null)
        {
            var values = await context.Request.ReadFormAsync(context.RequestAborted);
            context.RequestServices.GetRequiredService<PageState>().Refused =
                new RefusedForm(context.Request.Path, values, message, errors ?? new Dictionary<string, string>());
            if (errors is not { Count: > 0 } && context.Request.IsHtmx())
            {
                // The message is at the top of the page, and the form may be gone from it: htmx swaps the whole page.
                context.Response.Headers["HX-Retarget"] = "#main";
                context.Response.Headers["HX-Reselect"] = "#main";
                context.Response.Headers["HX-Reswap"] = "outerHTML";
            }

            return new PageAgain(status);
        }
    }

    /// <summary>Answers a form's post with its page, rendered as if it had been opened.</summary>
    private sealed class PageAgain(int status) : IResult
    {
        public Task ExecuteAsync(HttpContext context)
        {
            var template = context.GetEndpoint()!.Metadata.GetRequiredMetadata<FormPageMetadata>().Page;
            var page = context.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .First(e => e.RoutePattern.RawText == template && e.Metadata.GetMetadata<ComponentTypeMetadata>() is not null);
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
