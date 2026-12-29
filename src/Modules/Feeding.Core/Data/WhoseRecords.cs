namespace Feeding.Data;

/// <summary>
/// The child whose records this work is about: a request's is set before its method runs, and work with no request sets its own. It follows
/// the work through its awaits and into nothing else. Nobody is the start, and then reading or writing a child's record fails: it's never guessed.
/// </summary>
public static class WhoseRecords
{
    private const int Everybody = 0;
    private static readonly AsyncLocal<int?> Current = new();

    /// <summary>This child's, until it's disposed.</summary>
    public static IDisposable Of(int baby)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(baby);
        return new Until(baby);
    }

    /// <summary>Every child's: for an export, or finding which of them there's work for. A new record must then say whose it is itself.</summary>
    public static IDisposable Everyone() => new Until(Everybody);

    /// <summary>For work that's about no child, or doesn't know yet, wherever it was started from.</summary>
    public static IDisposable Nobody() => new Until(null);

    public static bool IsEveryone => Current.Value == Everybody;

    /// <summary>Null when it's nobody's or everyone's: for what only keeps things apart, such as a cache's key.</summary>
    public static int? BabyOrNull => Current.Value is > 0 and var baby ? baby : null;

    public static int Baby => BabyOrNull ?? throw new InvalidOperationException(IsEveryone
        ? "This is work for every child, so it must say whose this record is."
        : "This doesn't say which child's records it's about. Wrap the work in WhoseRecords.Of(baby).");

    private sealed class Until : IDisposable
    {
        private readonly int? before = Current.Value;
        public Until(int? baby) => Current.Value = baby;
        public void Dispose() => Current.Value = before;
    }
}
