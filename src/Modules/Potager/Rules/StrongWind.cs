using System.Globalization;

namespace Potager.Rules;

/// <summary>Wind that could bring down what's climbing.</summary>
public static class StrongWind
{
    /// <summary>"Strong wind tomorrow afternoon (gusts to 70 km/h): check ties and stakes." Empty when none is forecast, or the forecast is too old to go by.</summary>
    /// <param name="gust">In km/h, from which it's strong.</param>
    /// <param name="ahead">Hours.</param>
    public static string Says(HomeWeather? weather, DateTimeOffset now, TimeZoneInfo home, int gust, int ahead)
    {
        if (weather is null) return "";
        weather = weather.Within(HomeWeather.Stale, now);
        // An hour's gust is of the hour before it.
        var strong = weather.Hours.Where(h => h.At > now && h.At <= now.AddHours(ahead) && h.GustKmh >= gust).OrderBy(h => h.At).ToList();
        if (strong.Count == 0) return "";
        var (first, today) = (TimeZoneInfo.ConvertTime(strong[0].At.AddHours(-1), home), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, home).DateTime));
        var days = DateOnly.FromDateTime(first.DateTime).DayNumber - today.DayNumber;
        var when = (first.Hour, days > 0) switch
        {
            (var hour, _) when days > 1 => $"{(hour < 5 ? "early " : "")}on {first.DayOfWeek}{(hour < 5 ? "" : hour < 12 ? " morning" : hour < 17 ? " afternoon" : " evening")}",
            (< 5, _) => "overnight", (< 12, true) => "tomorrow morning", (< 12, false) => "this morning", (< 17, true) => "tomorrow afternoon", (< 17, false) => "this afternoon", (_, true) => "tomorrow evening", _ => "this evening",
        };
        return string.Create(CultureInfo.InvariantCulture, $"Strong wind {when} (gusts to {Math.Round(strong.Max(h => h.GustKmh!.Value), MidpointRounding.AwayFromZero):0} km/h): check ties and stakes.");
    }
}
