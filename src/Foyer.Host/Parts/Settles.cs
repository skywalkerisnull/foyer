namespace Foyer.Host.Parts;

/// <summary>
/// A time that containers have to agree on, while a change to it goes round: in the safe direction it counts at once, in the other only when all have had time to hear of it.
/// So when parts are to say more often that they're running, none is taken to have stopped before it has begun to.
/// </summary>
internal sealed class Settles(TimeProvider clock, bool longerIsSafe)
{
    private readonly Lock turn = new();
    private TimeSpan? inForce;
    private long? changed;

    /// <param name="said">What it's set to now, as far as this container has heard.</param>
    public TimeSpan Now(TimeSpan said)
    {
        lock (turn)
        {
            if (inForce is not { } now || said == now || said > now == longerIsSafe) (inForce, changed) = (said, null);
            else if (changed is not { } since) changed = clock.GetTimestamp();
            else if (clock.GetElapsedTime(since) >= Home.ServerSettings.HeardEverywhere) (inForce, changed) = (said, null);
            return inForce!.Value;
        }
    }
}

/// <summary>When to say again that the parts here are running. Asked every second, so a change to how often counts at once.</summary>
internal sealed class Beats(ISettings settings, TimeProvider clock)
{
    private readonly Settles every = new(clock, longerIsSafe: false);
    private long? last;

    public bool IsDue()
    {
        var beat = every.Now(settings.Get(PartSettings.Beat));
        // A second's timer is never quite a second.
        if (last is { } at && clock.GetElapsedTime(at) < beat - TimeSpan.FromMilliseconds(500)) return false;
        last = clock.GetTimestamp();
        return true;
    }
}
