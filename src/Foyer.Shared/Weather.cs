namespace Foyer;

/// <summary>
/// The weather where home is, for any part, wherever it runs (ADR-0015). Foyer fetches it; a part never does. Null until an adult has said where home is.
/// Look at its age before acting on it, and show <see cref="HomeWeather.Credit"/> with any of it.
/// </summary>
public interface IWeather
{
    /// <summary>These days at home, both included.</summary>
    Task<HomeWeather?> GetAsync(DateOnly first, DateOnly last, CancellationToken ct = default);
}

/// <summary>In the order the contract has them.</summary>
public enum Climate { Unknown, Tropical, Subtropical, WarmTemperate, CoolTemperate, Arid }

/// <param name="Climate">Chosen by an adult, else what it looks like.</param>
/// <param name="Latitude">To a tenth of a degree, for the sun.</param>
/// <param name="FetchedAt">Null: not yet.</param>
/// <param name="Usual">Empty until it's been worked out.</param>
/// <param name="FirstFrost">The usual first one: only its month and day mean anything. Null when there's no usual frost.</param>
public sealed record HomeWeather(string Town, Climate Climate, double Latitude, double Longitude, DateTimeOffset? FetchedAt, IReadOnlyList<WeatherHour> Hours, IReadOnlyList<WeatherDay> Days, IReadOnlyList<ClimateMonth> Usual, DateOnly? FirstFrost, DateOnly? LastFrost)
{
    /// <summary>What Open-Meteo asks for, as a link, wherever any of its weather is shown.</summary>
    public const string Credit = "Weather data by Open-Meteo.com", CreditUrl = "https://open-meteo.com/";

    /// <summary>Said to be old from here.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(6);

    /// <summary>Too old to act on from here.</summary>
    public static readonly TimeSpan TooOld = TimeSpan.FromHours(24);

    /// <summary>How old it is, in the words every page uses.</summary>
    public static string Age(DateTimeOffset? fetched, DateTimeOffset now, TimeZoneInfo home)
    {
        if (fetched is not { } at) return "No weather yet";
        var (age, words) = (now - at, System.Globalization.CultureInfo.GetCultureInfo("en-AU"));
        if (age >= TooOld) return "No weather since " + TimeZoneInfo.ConvertTime(at, home).ToString(age.TotalDays < 6 ? "dddd" : "d MMMM", words);
        var (minutes, hours) = ((int)age.TotalMinutes, (int)age.TotalHours);
        return "Weather from " + (minutes < 2 ? "just now" : minutes < 60 ? $"{minutes} minutes ago" : hours == 1 ? "an hour ago" : $"{hours} hours ago");
    }
}

/// <summary>An hour, in UTC. Rain, its chance, the gust and evapotranspiration are of the hour before it. What the service didn't give is null.</summary>
/// <param name="Forecast">It hadn't happened when it was fetched.</param>
public sealed record WeatherHour(DateTimeOffset At, double? TemperatureC, int? HumidityPct, double? DewPointC, double? RainMm, int? RainChancePct, double? WindKmh, double? GustKmh, int? WindFromDeg, int? CloudPct, double? Et0Mm, double? SoilC, bool Forecast, bool Daylight);

/// <summary>A day at home.</summary>
public sealed record WeatherDay(DateOnly Day, double? MinC, double? MaxC, double? RainMm, double? Et0Mm, double? GustKmh, bool Forecast, DateTimeOffset? Sunrise, DateTimeOffset? Sunset);

/// <summary>A usual month.</summary>
/// <param name="MeanEt0Mm">A day.</param>
public sealed record ClimateMonth(int Month, double MeanMinC, double MeanMaxC, double MeanRainMm, double MeanEt0Mm, double FrostNights);
