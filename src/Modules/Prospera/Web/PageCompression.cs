using Microsoft.AspNetCore.ResponseCompression;

namespace Prospera.Server.Web;

/// <summary>
/// Sends pages, scripts and styles compressed, about a tenth of their size. Compressing over HTTPS can give a secret on a page away to
/// someone who both watches the connection and makes the browser ask for that page over and over from a site of theirs (BREACH). So a
/// page is only compressed when the browser says that Prospera itself, or the person at the address bar, asked for it.
/// </summary>
internal static class PageCompression
{
    public static IServiceCollection AddPageCompression(this IServiceCollection services) => services.AddResponseCompression(o =>
    {
        o.EnableForHttps = true;
        o.MimeTypes = ["text/html", "text/css", "text/javascript", "image/svg+xml", "application/manifest+json"];
    });

    public static WebApplication UsePageCompression(this WebApplication app)
    {
        app.UseWhen(context => MayCompress(context.Request), branch => branch.UseResponseCompression());
        return app;
    }

    private static bool MayCompress(HttpRequest request) =>
        request.Path.StartsWithSegments("/css") || request.Path.StartsWithSegments("/js")
        || request.Headers["Sec-Fetch-Site"].ToString() is "same-origin" or "none";
}
