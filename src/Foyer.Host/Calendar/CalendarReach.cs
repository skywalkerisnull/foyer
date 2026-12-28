namespace Foyer.Host.Calendar;

/// <summary>Which days a copy of a calendar has all of, by when it was read. An old copy doesn't reach as far ahead as a new one.</summary>
internal sealed class CalendarReach(TimeProvider clock)
{
    /// <summary>How far back copies went before the calendar had months.</summary>
    public const int BackBefore = 7;

    /// <summary>When this Foyer started. A copy from before may be an earlier version's, so it's taken to go back only as far as that did until it's read again.</summary>
    public DateTimeOffset Began { get; } = clock.GetUtcNow();

    public bool Has(DateOnly day, DateTimeOffset readAt, TimeZoneInfo zone) => Has(day, readAt, Began, zone);

    /// <summary>Whether all of a day, by someone's clock, is in it.</summary>
    internal static bool Has(DateOnly day, DateTimeOffset readAt, DateTimeOffset began, TimeZoneInfo zone)
    {
        var from = readAt.AddDays(-(readAt < began ? BackBefore : CalendarReader.Back));
        // The last day is only as far as midnight UTC.
        var to = new DateTimeOffset(readAt.UtcDateTime.Date.AddDays(CalendarReader.Ahead), TimeSpan.Zero);
        return Midnight(day) >= from && Midnight(day.AddDays(1)) <= to;

        DateTimeOffset Midnight(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new(local, zone.GetUtcOffset(local));
        }
    }
}
