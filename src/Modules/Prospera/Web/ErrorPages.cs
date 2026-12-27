using Microsoft.AspNetCore.Diagnostics;
using Prospera.Server.Auth;

namespace Prospera.Server.Web;

/// <summary>
/// Failures and missing pages render <c>Pages/Error.razor</c>, with nothing of the failure in it. The API, health checks and
/// htmx requests keep their own bare error responses.
/// </summary>
internal static class ErrorPages
{
    /// <summary>The exception handler and status-code pages, re-executing <c>/error</c> and <c>/error/{status}</c>.</summary>
    public static WebApplication UseProsperaErrorPages(this WebApplication app)
    {
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandlingPath = "/error",
            CreateScopeForErrors = true,
            // PageFailureLog has logged it, without the message that the handler's own log would carry.
            SuppressDiagnosticsCallback = _ => true,
        });
        app.UseStatusCodePagesWithReExecute("/error/{0}", createScopeForStatusCodePages: true);
        app.Use(async (context, next) =>
        {
            if (context.Features.Get<IExceptionHandlerPathFeature>() is not null || context.Features.Get<IStatusCodeReExecuteFeature>() is not null)
            {
                // Re-executed: whatever failed (a form post too), the error page renders as a page.
                context.Request.Method = HttpMethods.Get;
            }
            else if (KeepsItsOwnErrors(context.Request) && context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            {
                pages.Enabled = false;
            }

            await next(context);
        });
        return app;
    }

    private static bool KeepsItsOwnErrors(HttpRequest request) =>
        AuthSetup.IsApiRequest(request)
        || request.Path.StartsWithSegments("/health")
        || request.Headers.ContainsKey("HX-Request")
        || request.IsFetchedPage();
}
