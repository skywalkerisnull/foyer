namespace Foyer;

/// <summary>
/// Something done without being asked for: when it's due, and not by looking every so often (ADR-0030). One loop in each container runs those of the parts that are there, for one home at a time. It's run as Foyer starts,
/// when its time has come, and when something was changed that it may go by: by whoever uses the part, or anything of Foyer's own. So it needn't know what changes it, only what it finds.
/// </summary>
public interface IDueWork
{
    /// <summary>"mise", or "home" for Foyer's own.</summary>
    string Part { get; }

    /// <summary>"reminders": kept with its next time, and its name in the traces.</summary>
    string Name { get; }

    /// <summary>Clearing up, which could as well wait a day: no change brings it forward.</summary>
    bool IsTidy => false;

    /// <summary>Of Foyer itself and no home's, such as whether the store for files is there.</summary>
    bool OfInstallation => false;

    /// <summary>Longer than this and it's stopped, as one that failed.</summary>
    TimeSpan Longest => TimeSpan.FromMinutes(10);

    /// <summary>How long it's left after each run, however much is changed meanwhile: it's run once for all of that. What it said is due is done at its time all the same.</summary>
    TimeSpan Rest => TimeSpan.Zero;

    /// <summary>Does what's due, and tells <paramref name="moments"/> when there's more. One that fails is tried again in a minute, then after longer. Two at once are never run for one home, but one may be run again though nothing's due.</summary>
    Task RunAsync(Moments moments, CancellationToken ct);
}

/// <summary>What a piece of <see cref="IDueWork"/> asks about the time, and how it's known when to run it next.</summary>
/// <param name="now">When it was begun.</param>
/// <param name="isUsed">Somebody has used the home in the last day.</param>
public sealed class Moments(DateTimeOffset now, bool isUsed = true)
{
    public DateTimeOffset Now => now;
    public bool IsUsed => isUsed;

    /// <summary>The earliest that was asked about and is still to come. In UTC, as the database takes no other.</summary>
    public DateTimeOffset? Next { get; private set; }

    /// <summary>Whether it's time, and not too late. One that's still to come is when this is run next, unless something else comes before it.</summary>
    /// <param name="at">When it's due.</param>
    /// <param name="goodFor">How long after that it's still worth doing; always, without.</param>
    public bool IsDue(DateTimeOffset at, TimeSpan? goodFor = null)
    {
        if (at > now) LookAgainAt(at);
        return at <= now && (goodFor is not { } good || now - at <= good);
    }

    /// <summary>For clearing up: in the small hours after a day the home was used, and not all homes at once. One that wasn't has little to clear, and is looked through within the month.</summary>
    public void LookAgainTonight(TimeZoneInfo zone)
    {
        if (!isUsed) return;
        var here = TimeZoneInfo.ConvertTime(now, zone);
        var three = here.Date.AddHours(here.Hour < 3 ? 3 : 27) - here.DateTime;
        LookAgainAt(now + three + TimeSpan.FromSeconds(Random.Shared.Next(3600)));
    }

    /// <summary>For what's only known up to then, or has to be asked of somebody else again.</summary>
    public void LookAgainAt(DateTimeOffset? at)
    {
        if (at is { } then && (Next is not { } next || then < next)) Next = then.ToUniversalTime();
    }
}
