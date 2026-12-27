namespace Prospera.Server.Infrastructure;

/// <summary>The calendar date where the household lives (<c>Household:TimeZone</c>), whatever zone the server runs in.</summary>
public sealed class HouseholdClock(TimeProvider clock, IConfiguration configuration)
{
    public const string DefaultTimeZone = "Australia/Sydney";

    private readonly TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(
        configuration["Household:TimeZone"] is { Length: > 0 } configured ? configured : DefaultTimeZone);

    /// <summary>The zone's name, for the database.</summary>
    public string ZoneId => zone.Id;

    public DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);

    /// <summary>A moment as the household's clocks show it.</summary>
    public DateTime Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, zone).DateTime;
}
