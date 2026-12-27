namespace Prospera.Server.Infrastructure;

/// <summary>
/// The calendar date where the household lives, whatever zone the server runs in: Foyer's own answer (<see cref="IZones.Home"/>), asked for each time, since
/// it can change while Foyer runs. Every figure goes by it. What a person's own date decides is with <see cref="PersonClock"/>.
/// </summary>
public sealed class HouseholdClock(TimeProvider clock, IZones zones)
{
    /// <summary>The zone's name, for the database.</summary>
    public string ZoneId => zones.Home.Id;

    public DateOnly Today() => TodayIn(zones.Home);

    /// <summary>The date it is now somewhere else.</summary>
    public DateOnly TodayIn(TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);

    /// <summary>A moment as the household's clocks show it.</summary>
    public DateTime Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, zones.Home).DateTime;
}
