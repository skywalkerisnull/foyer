namespace Foyer.Host.Accounts;

/// <summary>What somebody has in their hand, as far as their browser says: for what the pages call it, and nothing else.</summary>
/// <param name="Word">"phone", "tablet" or "computer".</param>
/// <param name="Name">What a passkey made on it is called until they say otherwise.</param>
public sealed record DeviceKind(string Word, string Name)
{
    /// <summary>Set by js/accounts.js: an iPad says it's a Mac, and only a script can tell.</summary>
    public const string TabletCookie = "foyer.tablet";

    public static DeviceKind Of(HttpRequest request) => Of(request.Headers.UserAgent.ToString(), request.Cookies.ContainsKey(TabletCookie));

    internal static DeviceKind Of(string says, bool tablet)
    {
        if (Has("iPhone") || Has("iPod")) return new("phone", "iPhone");
        if (Has("iPad") || (tablet && Has("Macintosh"))) return new("tablet", "iPad");
        if (Has("Android")) return Has("Mobile") ? new("phone", "Android phone") : new("tablet", "Android tablet");
        return new("computer", Has("Macintosh") ? "Mac" : Has("Windows") ? "Windows computer" : Has("CrOS") ? "Chromebook" : Has("Linux") ? "Linux computer" : "Computer");

        bool Has(string word) => says.Contains(word, StringComparison.Ordinal);
    }

    /// <summary>With the browser, for the list of where they're signed in: "iPhone, Safari".</summary>
    public string Said(HttpRequest request) => Said(request.Headers.UserAgent.ToString());

    internal string Said(string says)
    {
        // Most say they're several. What each alone says comes first.
        foreach (var (word, name) in new[] { ("SamsungBrowser", "Samsung Internet"), ("Edg", "Edge"), ("OPR/", "Opera"), ("FxiOS", "Firefox"), ("Firefox", "Firefox"), ("CriOS", "Chrome"), ("Chrome", "Chrome"), ("Safari", "Safari") })
        {
            if (says.Contains(word, StringComparison.Ordinal)) return $"{Name}, {name}";
        }

        return Name;
    }

    public bool IsComputer => Word == "computer";
}
