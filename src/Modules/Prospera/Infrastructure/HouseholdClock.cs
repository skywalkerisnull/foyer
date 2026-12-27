namespace Prospera.Server.Infrastructure;

/// <summary>
/// The calendar date where the household lives, whatever zone the server runs in: Foyer's <c>Home:TimeZone</c>. It's read each time and never kept, since it
/// can change while Foyer runs.
/// </summary>
public sealed class HouseholdClock(TimeProvider clock, IConfiguration configuration)
{
    /// <summary>What Foyer's own pages go by when nothing is set.</summary>
    public const string DefaultTimeZone = "Australia/Brisbane";

    private TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById(configuration["Home:TimeZone"] is { Length: > 0 } configured ? configured : DefaultTimeZone);

    /// <summary>The zone's name, for the database.</summary>
    public string ZoneId => Zone.Id;

    public DateOnly Today() => DateOnly.FromDateTime(Local(clock.GetUtcNow()));

    /// <summary>A moment as the household's clocks show it.</summary>
    public DateTime Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone).DateTime;
}
