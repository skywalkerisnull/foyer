namespace Foyer;

/// <summary>
/// For a call out of Foyer that's the installation's own and no home's, such as looking whose the file store is (ADR-0028, "Everything that goes out"). It says so and why, as one that only forgot its
/// home is refused.
/// </summary>
public static class InstallationsOwn
{
    private static readonly AsyncLocal<string?> Now = new();

    /// <summary>Why this is no home's, or null when nobody has said so. What's done for a home inside it is that home's all the same.</summary>
    public static string? Reason => CurrentHome.IdOrNone is null ? Now.Value : null;

    /// <summary>Until it's disposed of there's no home, and that's meant.</summary>
    /// <param name="reason">For whoever reads the code, and for a trace. Nothing of a home's.</param>
    public static IDisposable Call(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var before = new Back(Now.Value, CurrentHome.None());
        Now.Value = reason;
        return before;
    }

    private sealed class Back(string? was, IDisposable home) : IDisposable
    {
        public void Dispose()
        {
            Now.Value = was;
            home.Dispose();
        }
    }
}
