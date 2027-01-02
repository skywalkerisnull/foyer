namespace Foyer;

/// <summary>
/// The home whatever is being done is for (ADR-0028), for the length of a request or a job, and in all that's called meanwhile. Foyer says it once, in one place for each: where a request comes
/// in, and where a job is begun. Nothing else decides it, least of all a field, an address or a header. Where nobody has said, there is none, and it's never guessed.
/// </summary>
/// <remarks>It goes along with what's awaited and begun, but for work begun with <see cref="ExecutionContext.SuppressFlow"/>, a timer or a queue: that has to be told with <see cref="Be"/>.</remarks>
public static class CurrentHome
{
    private static readonly AsyncLocal<Guid?> Now = new();

    public static Guid Id => Now.Value ?? throw new InvalidOperationException("Nothing has said which home this is for. A request is told as it comes in; a job has to say it with CurrentHome.Be.");

    /// <summary>For what may also be done for no home at all.</summary>
    public static Guid? IdOrNone => Now.Value;

    /// <summary>Until it's disposed of, in whatever the caller does meanwhile.</summary>
    public static IDisposable Be(Guid home)
    {
        if (home == Guid.Empty) throw new ArgumentException("That's no home.", nameof(home));
        var before = new Back(Now.Value);
        Now.Value = home;
        return before;
    }

    /// <summary>For work that's the installation's own, begun where there may be a home.</summary>
    public static IDisposable None()
    {
        var before = new Back(Now.Value);
        Now.Value = null;
        return before;
    }

    private sealed class Back(Guid? was) : IDisposable
    {
        public void Dispose() => Now.Value = was;
    }
}
