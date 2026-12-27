namespace Foyer;

/// <summary>Addresses for a part's own files that carry a hash of what's in them, so a browser keeps one for good.</summary>
public interface IAssets
{
    /// <summary>"/mise/_assets/js/cook-live.js" becomes "/mise/_assets/js/cook-live.js?v=3f2a…".</summary>
    string Url(string path);
}

/// <summary>Which build this is: different for every one, and says nothing about it (a hash).</summary>
public sealed record BuildId(string Value);
