namespace Potager.Rules;

/// <summary>What day it is at home. Which zone that is belongs to Foyer.</summary>
public sealed class GardenClock(TimeProvider clock, IZones zones)
{
    public DateTimeOffset Now => clock.GetUtcNow();
    public TimeZoneInfo Zone => zones.Home;
    public DateOnly Today => DayOf(Now);
    public DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);

    /// <summary>When a clock on the wall at home says this. An hour the clocks skip is the one after.</summary>
    public static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var wall = day.ToDateTime(time);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall)).ToUniversalTime();
    }
}
