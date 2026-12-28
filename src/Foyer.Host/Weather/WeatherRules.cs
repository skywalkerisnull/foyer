using System.Globalization;
using Foyer.Host.Data;

namespace Foyer.Host.Weather;

/// <summary>What a place is kept to, and hours added up to days.</summary>
internal static class WeatherRules
{
    /// <summary>Fewer hours than this isn't a day: the first and last of an answer. The day the clocks go forward has 23.</summary>
    public const int WholeDay = 23;

    /// <summary>A tenth of a degree is 11 km at most, which is as fine as the forecast is.</summary>
    public static short Tenths(double degrees) => (short)Math.Round(degrees * 10, MidpointRounding.AwayFromZero);

    public static short Height(int metres) => (short)(Math.Round(metres / 50.0, MidpointRounding.AwayFromZero) * 50);

    public static string Degrees(short tenths) => (tenths / 10m).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Exactly what goes out, in words.</summary>
    public static string Sent(WeatherPlaceEntity place) =>
        $"{Degrees(place.LatitudeTenths)}, {Degrees(place.LongitudeTenths)}{(place.ElevationM is { } metres ? $" and {metres} m" : "")}".Replace('-', '−');

    public static DateOnly DayOf(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    public static DateTimeOffset Begins(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>What fell, blew or dried in an hour is of the hour before its time, so midnight's belongs to the day that's ending.</summary>
    public static IReadOnlyList<WeatherDayEntity> Days(IEnumerable<WeatherHourEntity> hours, TimeZoneInfo zone)
    {
        var all = hours.ToList();
        var during = all.ToLookup(h => DayOf(h.At.AddHours(-1), zone));
        return [.. all.GroupBy(h => DayOf(h.At, zone)).OrderBy(d => d.Key).Select(d => new WeatherDayEntity
        {
            Day = d.Key, MinC = d.Min(h => h.TemperatureC), MaxC = d.Max(h => h.TemperatureC), RainMm = Sum(during[d.Key].Select(h => h.RainMm)), Et0Mm = Sum(during[d.Key].Select(h => h.Et0Mm)),
            GustKmh = during[d.Key].Max(h => h.GustKmh), Hours = (short)d.Count(), Forecast = d.Any(h => h.Forecast),
        })];
    }

    /// <summary>Null when none of them is known, rather than nothing.</summary>
    private static decimal? Sum(IEnumerable<decimal?> figures) => figures.Aggregate((decimal?)null, (sum, f) => f is null ? sum : (sum ?? 0) + f);
}
