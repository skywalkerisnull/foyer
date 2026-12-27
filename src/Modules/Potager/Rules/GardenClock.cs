namespace Potager.Rules;

/// <summary>What day it is at home. The time zone is a setting, so it's read each time.</summary>
public sealed class GardenClock(TimeProvider clock, IConfiguration configuration)
{
    public DateTimeOffset Now => clock.GetUtcNow();
    public TimeZoneInfo Zone => TimeZoneInfo.FindSystemTimeZoneById(configuration["Home:TimeZone"] ?? "Australia/Brisbane");
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now, Zone).DateTime);

    /// <summary>When a clock on the wall at home says this. An hour the clocks skip is the one after.</summary>
    public static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var wall = day.ToDateTime(time);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall)).ToUniversalTime();
    }
}
