using Microsoft.Extensions.Options;
using Prospera.Server.Auth;

namespace Prospera.Server.Web;

/// <summary>The headers of an internet-facing app that shows financial data.</summary>
internal static class SecurityHeaders
{
    /// <summary>On every response, failures too. Goes first in the pipeline.</summary>
    public static WebApplication UseProsperaSecurityHeaders(this WebApplication app)
    {
        var policy = ContentSecurityPolicy(app.Services.GetRequiredService<IOptions<ProsperaAuthOptions>>().Value.Authority);
        app.Use((context, next) =>
        {
            // As the response starts: the exception handler clears any header set before it.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.ContentSecurityPolicy = policy;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                // Our own pages still get the address: FormPage uses it to go back.
                headers["Referrer-Policy"] = "same-origin";
                return Task.CompletedTask;
            });
            return next(context);
        });
        return app;
    }

    /// <summary>Pages and API answers are never kept by a browser or a proxy. Goes after static files, which may be.</summary>
    public static WebApplication UseNoStore(this WebApplication app)
    {
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next(context);
        });
        return app;
    }

    /// <summary>
    /// Only our own files, and no inline script or style element. Two deliberate exceptions: style attributes are allowed
    /// (<c>style-src-attr</c>) because bar widths are data, and forms may lead to the sign-in provider, because browsers apply
    /// <c>form-action</c> to the redirects after a post (signing out, or signing in again).
    /// </summary>
    internal static string ContentSecurityPolicy(string authority) =>
        "default-src 'none'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self'; font-src 'self'; manifest-src 'self'; "
        + $"connect-src 'self'; form-action 'self' {new Uri(authority).GetLeftPart(UriPartial.Authority)}; base-uri 'none'; frame-ancestors 'none'";
}
