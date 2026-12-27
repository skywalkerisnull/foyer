namespace Prospera.Server.Web;

/// <summary>Guards against open redirects: every address taken from a request goes through here before it is redirected to.</summary>
internal static class LocalUrl
{
    /// <summary>
    /// The address when it is a path on this site, otherwise Prospera's home. A path starts with one slash that no slash or backslash
    /// follows, and has no control characters, which a browser would drop.
    /// </summary>
    public static string Safe(string? url) =>
        url is ['/', ..] and not ['/', '/' or '\\', ..] && !url.Any(char.IsControl) ? url : ProsperaAddress.Home;
}
