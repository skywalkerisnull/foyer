namespace Foyer;

/// <summary>A file somebody gave Foyer to keep, sent back to a browser.</summary>
public static class GivenFile
{
    /// <summary>
    /// The content security policy for it: nothing in it runs, loads or sends anything, and it isn't part of Foyer's own site. An answer that
    /// says exactly this keeps it, in place of the pages' one (Pipeline.UseOurHeaders). Styles are for the browser's own way of showing a picture.
    /// </summary>
    public const string Policy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; sandbox";
}
