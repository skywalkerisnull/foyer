namespace Foyer;

/// <summary>
/// The weather where home is, for any part, wherever it runs (ADR-0015). Foyer fetches it, from the household's Home Assistant or Open-Meteo; a part never does. Null until an adult has said where home is.
/// Many sources lack gusts, humidity or the chance of rain: a figure that isn't there is null, and a rule that needs it can't say.
/// Take it <see cref="HomeWeather.Within"/> an age before acting on it, and show <see cref="HomeWeather.Credit"/> with any of it.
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
/// <param name="FetchedAt">When its days were. Null: not yet.</param>
/// <param name="Usual">Empty until it's been worked out.</param>
/// <param name="FirstFrost">The usual first one: only its month and day mean anything. Null when there's no usual frost.</param>
/// <param name="Credit">Whom to thank, wherever any of it is shown, linked to <paramref name="CreditUrl"/> when that isn't empty.</param>
/// <param name="Trouble">Why there's nothing newer, or what's missing, in words. Empty when all is well.</param>
public sealed record HomeWeather(string Town, Climate Climate, double Latitude, double Longitude, DateTimeOffset? FetchedAt, IReadOnlyList<WeatherHour> Hours, IReadOnlyList<WeatherDay> Days, IReadOnlyList<ClimateMonth> Usual, DateOnly? FirstFrost, DateOnly? LastFrost,
    string Credit, string CreditUrl, string Trouble)
{
    /// <summary>When its hours were fetched: a source can give the days and not the hours, and then the hours before are kept. Null: it has none.</summary>
    public DateTimeOffset? HoursAt { get; init; } = FetchedAt;

    /// <summary>When the older of the two was, for saying how old it is.</summary>
    public DateTimeOffset? Oldest => HoursAt < FetchedAt ? HoursAt : FetchedAt;

    /// <summary>Without its hours, or its days, when those are this old: each is judged by its own age before it's acted on.</summary>
    public HomeWeather Within(TimeSpan age, DateTimeOffset now) => this with { Hours = now - HoursAt < age ? Hours : [], Days = now - FetchedAt < age ? Days : [] };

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
public sealed record WeatherHour(DateTimeOffset At, double? TemperatureC, int? HumidityPct, double? DewPointC, double? RainMm, int? RainChancePct, double? WindKmh, double? GustKmh, int? WindFromDeg, int? CloudPct, double? Et0Mm, double? SoilC, bool Forecast, bool Daylight)
{
    /// <summary>The wind as it was forecast, up at ten metres, beside <see cref="WindKmh"/>, which is a sensor's at home where there is one, at a height nobody has said.</summary>
    public double? ForecastWindKmh { get; init; }
}

/// <summary>A day at home.</summary>
/// <param name="Et0Rough">Worked out from the day's temperatures alone, for want of better.</param>
public sealed record WeatherDay(DateOnly Day, double? MinC, double? MaxC, double? RainMm, double? Et0Mm, double? GustKmh, bool Forecast, DateTimeOffset? Sunrise, DateTimeOffset? Sunset, bool Et0Rough);

/// <summary>A usual month.</summary>
/// <param name="MeanEt0Mm">A day.</param>
public sealed record ClimateMonth(int Month, double MeanMinC, double MeanMaxC, double MeanRainMm, double MeanEt0Mm, double FrostNights);
