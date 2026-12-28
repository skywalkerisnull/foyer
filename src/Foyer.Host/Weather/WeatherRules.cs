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

    /// <summary>Whom to thank, wherever any of it is shown.</summary>
    public static string Credit(WeatherPlaceEntity place)
    {
        var house = string.IsNullOrEmpty(place.HouseCredit) ? "Weather from your Home Assistant" : $"Weather from your Home Assistant: {place.HouseCredit}";
        return place.Source == WeatherPlaceEntity.HomeAssistant ? place.FillIn ? $"{house}. {OpenMeteo.Credit}" : house : place.Source == WeatherPlaceEntity.OpenMeteo ? OpenMeteo.Credit : "";
    }

    public static DateOnly DayOf(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    public static DateTimeOffset Begins(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>
    /// What fell, blew or dried in an hour is of the hour before its time, so midnight's belongs to the day that's ending. A figure missing for more than an hour of the day isn't known for the day: part of its
    /// rain isn't its rain.
    /// </summary>
    public static IReadOnlyList<WeatherDayEntity> Days(IEnumerable<WeatherHourEntity> hours, TimeZoneInfo zone)
    {
        var all = hours.ToList();
        var during = all.ToLookup(h => DayOf(h.At.AddHours(-1), zone));
        return [.. all.GroupBy(h => DayOf(h.At, zone)).OrderBy(d => d.Key).Select(d => new WeatherDayEntity
        {
            Day = d.Key, MinC = Whole(d, h => h.TemperatureC)?.Min(), MaxC = Whole(d, h => h.TemperatureC)?.Max(), RainMm = Whole(during[d.Key], h => h.RainMm)?.Sum(), Et0Mm = Whole(during[d.Key], h => h.Et0Mm)?.Sum(),
            GustKmh = Whole(during[d.Key], h => h.GustKmh)?.Max(), Hours = (short)d.Count(), Forecast = d.Any(h => h.Forecast),
        })];
    }

    private static List<decimal>? Whole(IEnumerable<WeatherHourEntity> hours, Func<WeatherHourEntity, decimal?> of)
    {
        var all = hours.Select(of).ToList();
        var known = all.OfType<decimal>().ToList();
        return known.Count > 0 && known.Count >= all.Count - 1 ? known : null;
    }

    /// <summary>
    /// The days to keep from this one on: added up from their hours, and where those don't reach, as the forecast gives the day. One that was whole when it was last fetched stays when there's less of it now.
    /// Evapotranspiration nobody gave is worked out from the day's temperatures, and marked.
    /// </summary>
    /// <param name="after">The hours after this day are an older forecast's than the days given, so those go first.</param>
    public static IReadOnlyList<WeatherDayEntity> Complete(IReadOnlyList<WeatherDayEntity> added, IReadOnlyList<WeatherDayEntity> given, IReadOnlyList<WeatherDayEntity> had, double latitude, DateOnly? after = null)
    {
        var (sums, whole, before) = (added.ToDictionary(d => d.Day), given.ToDictionary(d => d.Day), had.Where(d => d.Hours >= WholeDay).ToDictionary(d => d.Day));
        return [.. sums.Keys.Union(whole.Keys).Order().Select(day =>
        {
            var (sum, its, old) = (sums.GetValueOrDefault(day), whole.GetValueOrDefault(day), before.GetValueOrDefault(day));
            var enough = sum?.Hours >= WholeDay && !(its is not null && day > after);
            if (!enough && its is null) return old is not null ? Same(old) : sum!;
            var kept = new WeatherDayEntity
            {
                Day = day, Hours = Math.Max(sum?.Hours ?? 0, (short)WholeDay), Forecast = its is not null && !enough || sum!.Forecast,
                MinC = enough ? sum!.MinC ?? its?.MinC : its!.MinC ?? old?.MinC, MaxC = enough ? sum!.MaxC ?? its?.MaxC : its!.MaxC ?? old?.MaxC, RainMm = enough ? sum!.RainMm ?? its?.RainMm : its!.RainMm ?? old?.RainMm,
                GustKmh = enough ? sum!.GustKmh ?? its?.GustKmh : its!.GustKmh ?? old?.GustKmh, Et0Mm = enough ? sum!.Et0Mm : null,
            };
            if (kept.Et0Mm is null)
            {
                kept.Et0Mm = Evaporation.Rough(day, latitude, kept.MinC, kept.MaxC);
                kept.Et0Rough = kept.Et0Mm is not null;
            }

            return kept;
        })];

        static WeatherDayEntity Same(WeatherDayEntity d) => new() { Day = d.Day, Hours = d.Hours, Forecast = d.Forecast, MinC = d.MinC, MaxC = d.MaxC, RainMm = d.RainMm, GustKmh = d.GustKmh, Et0Mm = d.Et0Mm, Et0Rough = d.Et0Rough };
    }
}
