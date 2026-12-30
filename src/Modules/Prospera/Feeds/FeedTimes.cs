using Prospera.Server.Data;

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

    /// <summary>
    /// When a turn is, by the time of day the home has now: it was booked by the one there was then, and nobody says when that is changed. Only the ordinary turn moves. One that is due or being asked
    /// stays, and so does one after a round without an answer, which waits for the provider. None moves to a later day than it was booked for: that would pass over a day.
    /// </summary>
    /// <param name="since">When the time of day was last looked at: a new time that has come since then has come, and isn't tomorrow's. The present when that isn't known.</param>
    public static DateTimeOffset Due(FeedTurnEntity turn, bool isPaused, DateTimeOffset now, TimeZoneInfo home, TimeOnly at, DateTimeOffset? since = null)
    {
        if (isPaused || turn.Failures > 0 || turn.DueAt <= now || turn.ClaimedUntil > now || Next(now, home, at, turn.ConnectionId) == turn.DueAt) return turn.DueAt;
        var due = Next(since ?? now, home, at, turn.ConnectionId);
        return Day(due) > Day(turn.DueAt) ? turn.DueAt : due;

        DateOnly Day(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, home).DateTime);
    }

    /// <summary>When to try again after so many rounds running without an answer: soon, then later, then the next day. Never before the provider said.</summary>
    public static DateTimeOffset Retry(DateTimeOffset now, TimeZoneInfo home, TimeOnly at, Guid connection, int failures, TimeSpan? after)
    {
        var next = failures <= Again.Length ? now + Again[failures - 1] : Next(now, home, at, connection);
        return after is { } wait && now + wait > next ? now + wait : next;
    }
}
