namespace Prospera.Server.Feeds;

/// <summary>When a connection is next asked.</summary>
internal static class FeedTimes
{
    /// <summary>One account isn't read again sooner than this: the provider has nothing newer.</summary>
    public static readonly TimeSpan Apart = TimeSpan.FromHours(6);

    /// <summary>How long a round may keep a connection without saying that it still has it.</summary>
    public static readonly TimeSpan Claim = TimeSpan.FromMinutes(10);

    /// <summary>Connections start up to this many minutes apart, so that several don't go at once.</summary>
    private const int Spread = 20;

    private static readonly TimeSpan[] Again = [TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3)];

    /// <summary>Not while the backup is made, at half past two: what is late waits.</summary>
    public static bool IsQuiet(DateTimeOffset now, TimeZoneInfo home) => TimeZoneInfo.ConvertTime(now, home).Hour is 2 or 3;

    /// <summary>The next time of day that a connection goes by itself.</summary>
    /// <param name="at">The time the home chose, never between two and four, so that every day has it.</param>
    public static DateTimeOffset Next(DateTimeOffset now, TimeZoneInfo home, TimeOnly at, Guid connection)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, home).DateTime);
        // Always the same for one connection. Not its hash code, which is another one after each start.
        var own = connection.ToByteArray()[^1] % (Spread + 1);
        var today = On(day);
        return today > now ? today : On(day.AddDays(1));

        DateTimeOffset On(DateOnly date) => new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(at), home)).AddMinutes(own);
    }

    /// <summary>When to try again after so many rounds running without an answer: soon, then later, then the next day. Never before the provider said.</summary>
    public static DateTimeOffset Retry(DateTimeOffset now, TimeZoneInfo home, TimeOnly at, Guid connection, int failures, TimeSpan? after)
    {
        var next = failures <= Again.Length ? now + Again[failures - 1] : Next(now, home, at, connection);
        return after is { } wait && now + wait > next ? now + wait : next;
    }
}
