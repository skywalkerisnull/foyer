
namespace Foyer.Host.Infrastructure;

/// <summary>
/// Sends pages, files and data compressed, about a tenth of their size. Compressing over HTTPS can give a secret on a page away to
/// someone who both watches the connection and makes the browser ask for that page over and over from a site of theirs (BREACH). So a
/// page is only compressed when the browser says Foyer itself, or the person at the address bar, asked for it. Files hold no
/// secrets, and an app's token isn't something another site can make a browser send.
/// </summary>
internal static class Compression
{
    public static void AddOurCompression(this IServiceCollection services) => services.AddResponseCompression(o =>
    {
        o.EnableForHttps = true;
        o.MimeTypes = ["text/html", "text/css", "text/javascript", "image/svg+xml", "application/json", "application/manifest+json"];
    });

    public static void UseOurCompression(this WebApplication app) => app.UseWhen(c => MayCompress(c.Request), branch => branch.UseResponseCompression());

    internal static bool MayCompress(HttpRequest request) =>
        request.Headers["Sec-Fetch-Site"].ToString() is "same-origin" or "none"
        || request.Path.StartsWithSegments(Assets.ShellPath) || request.Path.Value?.Split('/') is [_, _, "_assets", ..]
        || request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
}
