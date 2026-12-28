namespace Foyer;

/// <summary>
/// How times and amounts are written for whoever is being written for, so that a page needn't be told. Foyer sets it for each request, once it knows who is asking. What's written with nobody asking,
/// such as a notice, says for whom with <see cref="For"/>; otherwise it's the usual.
/// </summary>
public static class Wording
{
    private sealed record Way(bool Hours24, string Currency);

    private static readonly Way Usual = new(false, "$");
    private static readonly AsyncLocal<Way?> Now = new();

    /// <summary>A time of day, for <c>ToString</c>: "h:mm tt", or "HH:mm".</summary>
    public static string Time => Is24Hours ? "HH:mm" : "h:mm tt";
    /// <summary>One that's on the hour: "h tt", or "HH:mm".</summary>
    public static string Hour => Is24Hours ? "HH:mm" : "h tt";
    public static bool Is24Hours => (Now.Value ?? Usual).Hours24;
    /// <summary>What goes before an amount the home typed itself.</summary>
    public static string Currency => (Now.Value ?? Usual).Currency;

    /// <summary>Until it's disposed of, in whatever the caller does meanwhile.</summary>
    public static IDisposable For(ISettings settings, Whom whom)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var before = new Back(Now.Value);
        Now.Value = new(settings.Get(HouseSettings.Clock, whom) == "24", settings.Get(HouseSettings.Currency));
        return before;
    }

    private sealed class Back(Way? was) : IDisposable
    {
        public void Dispose() => Now.Value = was;
    }
}
