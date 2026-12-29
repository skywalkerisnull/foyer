namespace Foyer.Host.Data;

/// <summary>Where home is, for the weather: one row, and none until an adult says. Never finer than what's sent.</summary>
public sealed class WeatherPlaceEntity
{
    public const short Only = 1;

    public short Id { get; set; } = Only;
    /// <summary>For people to read. Never sent.</summary>
    public required string Town { get; set; }
    public short LatitudeTenths { get; set; }
    public short LongitudeTenths { get; set; }
    public short? ElevationM { get; set; }
    /// <summary>What an adult chose; 0 follows the suggestion.</summary>
    public short Climate { get; set; }
    public short SuggestedClimate { get; set; }
    /// <summary>The usual first and last: only the month and day mean anything.</summary>
    public DateOnly? FirstFrost { get; set; }
    public DateOnly? LastFrost { get; set; }
    /// <summary>What an adult typed, in place of those.</summary>
    public DateOnly? OwnFirstFrost { get; set; }
    public DateOnly? OwnLastFrost { get; set; }
    /// <summary>The years the usual weather was worked out from.</summary>
    public DateOnly? ClimateFrom { get; set; }
    public DateOnly? ClimateTo { get; set; }
    public Guid? SetBy { get; set; }
    /// <summary>When this place was chosen. A fetch begun for another isn't kept.</summary>
    public DateTimeOffset SetAt { get; set; }
    public DateTimeOffset NextFetchAt { get; set; }
    public DateTimeOffset? LastTriedAt { get; set; }
    /// <summary>When the days were last given.</summary>
    public DateTimeOffset? LastOkAt { get; set; }
    /// <summary>When the hours were. Null: there are none to come.</summary>
    public DateTimeOffset? HoursAt { get; set; }
    public short Failures { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public const short NotChosen = 0, OpenMeteo = 1, HomeAssistant = 2;

    /// <summary>Where its weather comes from. Until that's chosen nothing is asked for.</summary>
    public short Source { get; set; }
    /// <summary>Home Assistant's own ids: its weather, and what it measures at home.</summary>
    public string? HouseWeather { get; set; }
    public string? RainSensor { get; set; }
    public string? WindSensor { get; set; }
    public string? GustSensor { get; set; }
    public string? TemperatureSensor { get; set; }
    public string? HumiditySensor { get; set; }
    /// <summary>What Home Assistant doesn't have is asked of Open-Meteo.</summary>
    public bool FillIn { get; set; }
    /// <summary>Whom Home Assistant's weather says to credit.</summary>
    public string? HouseCredit { get; set; }
    /// <summary>What went wrong last, in words; empty when nothing did.</summary>
    public string Trouble { get; set; } = "";

    /// <summary>Whether anything about this place goes out of the house.</summary>
    public bool AsksOpenMeteo => Source == OpenMeteo || (Source == HomeAssistant && FillIn);
    public DateOnly? UsualFirstFrost => OwnFirstFrost ?? FirstFrost;
    public DateOnly? UsualLastFrost => OwnLastFrost ?? LastFrost;
}

public sealed class WeatherHourEntity
{
    public DateTimeOffset At { get; set; }
    public decimal? TemperatureC { get; set; }
    public short? HumidityPct { get; set; }
    public decimal? DewPointC { get; set; }
    public decimal? RainMm { get; set; }
    public short? RainChancePct { get; set; }
    public decimal? WindKmh { get; set; }
    /// <summary>As it was forecast, whatever a sensor measured.</summary>
    public decimal? ForecastWindKmh { get; set; }
    public decimal? GustKmh { get; set; }
    public short? WindFromDeg { get; set; }
    public short? CloudPct { get; set; }
    public decimal? Et0Mm { get; set; }
    public decimal? SoilC { get; set; }
    public bool Forecast { get; set; }
}

public sealed class WeatherDayEntity
{
    public DateOnly Day { get; set; }
    public decimal? MinC { get; set; }
    public decimal? MaxC { get; set; }
    public decimal? RainMm { get; set; }
    public decimal? Et0Mm { get; set; }
    /// <summary>Worked out from the day's temperatures alone.</summary>
    public bool Et0Rough { get; set; }
    public decimal? GustKmh { get; set; }
    /// <summary>How many of its hours there were.</summary>
    public short Hours { get; set; }
    public bool Forecast { get; set; }
}

public sealed class ClimateMonthEntity
{
    public short Month { get; set; }
    public decimal MeanMinC { get; set; }
    public decimal MeanMaxC { get; set; }
    public decimal MeanRainMm { get; set; }
    public decimal MeanEt0Mm { get; set; }
    public decimal FrostNights { get; set; }
}
