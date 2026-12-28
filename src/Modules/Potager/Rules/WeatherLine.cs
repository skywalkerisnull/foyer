using System.Globalization;

namespace Potager.Rules;

/// <summary>"24° · wind 9 km/h · no rain today", of whatever there is: many sources lack one or another, and what isn't known isn't said.</summary>
public static class WeatherLine
{
    public static string Of(HomeWeather weather, DateTimeOffset now, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(weather);
        if (weather.FetchedAt is not { } fetched || now - fetched >= HomeWeather.TooOld) return "";
        var hour = weather.Hours.Where(h => h.At <= now && now - h.At < TimeSpan.FromHours(2)).MaxBy(h => h.At);
        var rain = weather.Days.FirstOrDefault(d => d.Day == today)?.RainMm;
        return string.Join(" · ", ((string?[])
        [
            hour?.TemperatureC is { } t ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(t, MidpointRounding.AwayFromZero) + 0.0:0}°") : null,
            hour?.WindKmh is { } wind ? string.Create(CultureInfo.InvariantCulture, $"wind {Math.Round(wind, MidpointRounding.AwayFromZero):0} km/h") : null,
            rain is not { } mm ? null : mm < 0.2 ? "no rain today" : mm < 1 ? "a little rain today" : string.Create(CultureInfo.InvariantCulture, $"about {Math.Round(mm, MidpointRounding.AwayFromZero):0} mm of rain today"),
        ]).Where(s => s is not null));
    }
}
