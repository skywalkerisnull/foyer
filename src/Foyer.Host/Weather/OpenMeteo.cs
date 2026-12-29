using System.Globalization;
using System.Net;
using System.Text.Json;
using Foyer.Host.Data;

namespace Foyer.Host.Weather;

/// <summary>The weather service didn't answer as it should. Says which way, and never what was asked.</summary>
/// <param name="TooMany">It asked not to be asked so often.</param>
internal sealed class NoWeatherException(string why, bool tooMany = false, Exception? inner = null) : Exception(why, inner)
{
    public bool TooMany => tooMany;
}

/// <summary>
/// Asks Open-Meteo (https://open-meteo.com/en/docs), on its free terms for a home. What goes out is the place to a tenth of a degree, its height to 50 m and the figures wanted, and nothing else
/// (ADR-0015): what's asked for is written here, and the handler adds no cookie, trace or address of Foyer's.
/// </summary>
internal sealed class OpenMeteo(IHttpClientFactory http, IConfiguration configuration)
{
    public const string Client = "weather", Agent = "home-weather/1", Credit = "Weather data by Open-Meteo.com", Address = "https://open-meteo.com/";
    public const int MostBytes = 1 << 20;
    private const int DaysBack = 7, DaysOn = 8;
    private const string OwnKey = "Weather:BaseUrl";

    private static readonly string[] Hourly =
        ["temperature_2m", "relative_humidity_2m", "dew_point_2m", "precipitation", "precipitation_probability", "wind_speed_10m", "wind_gusts_10m", "wind_direction_10m", "cloud_cover", "et0_fao_evapotranspiration", "soil_temperature_6cm"];

    private static readonly string[] Daily = ["temperature_2m_min", "temperature_2m_max", "precipitation_sum", "et0_fao_evapotranspiration"];

    /// <summary>One the household runs itself is on its own network, where nothing else may be reached.</summary>
    public static SocketsHttpHandler CreateHandler(IConfiguration configuration)
    {
        var handler = string.IsNullOrEmpty(configuration[OwnKey]) ? SafeHttp.CreateHandler() : new SocketsHttpHandler();
        (handler.UseCookies, handler.AllowAutoRedirect, handler.ActivityHeadersPropagator) = (false, false, null);
        return handler;
    }

    /// <summary>The last week and the next, by the hour. Its days are UTC's, so there's one more: before ten in the morning in Brisbane, the seventh day from today would be cut short.</summary>
    public async Task<IReadOnlyList<WeatherHourEntity>> ForecastAsync(WeatherPlaceEntity place, DateTimeOffset now, CancellationToken ct)
    {
        using var answer = await AskAsync($"{At("https://api.open-meteo.com")}/v1/forecast?{Where(place)}&hourly={string.Join(',', Hourly)}&past_days={DaysBack}&forecast_days={DaysOn}&wind_speed_unit=kmh&timeformat=unixtime", ct);
        return Read(() =>
        {
            var hourly = answer.RootElement.GetProperty("hourly");
            var times = hourly.GetProperty("time").EnumerateArray().Select(t => DateTimeOffset.FromUnixTimeSeconds(t.GetInt64())).ToList();
            // Every hour asked for and no others; a midnight between asking and answering moves them by a day.
            var begins = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-DaysBack);
            if (times.Count != (DaysBack + DaysOn) * 24 || times.Zip(times.Skip(1)).Any(t => t.Second - t.First != TimeSpan.FromHours(1)) || (times[0] - begins).Duration() > TimeSpan.FromDays(1)) throw new FormatException();
            decimal?[] Of(string name, decimal least, decimal most, int places) => Figures(hourly, name, times.Count, least, most, places);
            var (temperature, humidity, dew) = (Of("temperature_2m", -60, 60, 1), Of("relative_humidity_2m", 0, 100, 0), Of("dew_point_2m", -80, 60, 1));
            var (rain, chance, wind, gust) = (Of("precipitation", 0, 500, 2), Of("precipitation_probability", 0, 100, 0), Of("wind_speed_10m", 0, 500, 1), Of("wind_gusts_10m", 0, 500, 1));
            var (from, cloud, drying, soil) = (Of("wind_direction_10m", 0, 360, 0), Of("cloud_cover", 0, 100, 0), Of("et0_fao_evapotranspiration", 0, 10, 2), Of("soil_temperature_6cm", -60, 80, 1));
            // From a model that has stopped, or is behind, there's nothing for now.
            if (temperature[(int)(now - times[0]).TotalHours] is null) throw new FormatException();
            return times.Select((at, i) => new WeatherHourEntity
            {
                At = at, TemperatureC = temperature[i], HumidityPct = (short?)humidity[i], DewPointC = dew[i], RainMm = rain[i], RainChancePct = (short?)chance[i], WindKmh = wind[i], ForecastWindKmh = wind[i], GustKmh = gust[i],
                WindFromDeg = (short?)from[i], CloudPct = (short?)cloud[i], Et0Mm = drying[i], SoilC = soil[i], Forecast = at > now,
            }).ToList();
        });
    }

    /// <summary>Days long past, by the clock there: the service works out which from the point it's given.</summary>
    public async Task<IReadOnlyList<PastDay>> PastAsync(WeatherPlaceEntity place, DateOnly from, DateOnly to, CancellationToken ct)
    {
        using var answer = await AskAsync($"{At("https://archive-api.open-meteo.com")}/v1/archive?{Where(place)}&start_date={from:yyyy-MM-dd}&end_date={to:yyyy-MM-dd}&daily={string.Join(',', Daily)}&timezone=auto", ct);
        return Read(() =>
        {
            var daily = answer.RootElement.GetProperty("daily");
            var days = daily.GetProperty("time").EnumerateArray().Select(t => DateOnly.ParseExact(t.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
            var (min, max) = (Figures(daily, Daily[0], days.Count, -60, 60, 1), Figures(daily, Daily[1], days.Count, -60, 60, 1));
            var (rain, drying) = (Figures(daily, Daily[2], days.Count, 0, 2000, 2), Figures(daily, Daily[3], days.Count, 0, 50, 2));
            // Usual means nothing with much of it missing.
            if (days.Count != to.DayNumber - from.DayNumber + 1 || days.Index().Any(d => d.Item != from.AddDays(d.Index)) || new[] { min, max, rain, drying }.Any(f => f.Count(d => d is null) > days.Count / 20)) throw new FormatException();
            return days.Select((day, i) => new PastDay(day, min[i], max[i], rain[i], drying[i])).ToList();
        });
    }

    private string At(string usual) => (configuration[OwnKey] is { Length: > 0 } own ? own : usual).TrimEnd('/');

    private static string Where(WeatherPlaceEntity place) =>
        $"latitude={WeatherRules.Degrees(place.LatitudeTenths)}&longitude={WeatherRules.Degrees(place.LongitudeTenths)}{(place.ElevationM is { } metres ? string.Create(CultureInfo.InvariantCulture, $"&elevation={metres}") : "")}";

    private async Task<JsonDocument> AskAsync(string address, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Options.Set(Calendar.WebCalendars.Secret, true);
            request.Headers.UserAgent.ParseAdd(Agent);
            using var answer = await http.CreateClient(Client).SendAsync(request, ct);
            if (!answer.IsSuccessStatusCode) throw new NoWeatherException($"It answered {(int)answer.StatusCode}.", answer.StatusCode == HttpStatusCode.TooManyRequests);
            return JsonDocument.Parse(await answer.Content.ReadAsByteArrayAsync(ct));
        }
        catch (JsonException ex)
        {
            throw new NoWeatherException("Its answer isn't JSON.", inner: ex);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new NoWeatherException("It didn't answer.", inner: ex);
        }
    }

    /// <summary>All of it or none: an answer that isn't as documented is no answer.</summary>
    private static T Read<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            throw new NoWeatherException("Its answer isn't as documented.", inner: ex);
        }
    }

    private static decimal?[] Figures(JsonElement from, string name, int count, decimal least, decimal most, int places)
    {
        decimal?[] figures = [.. from.GetProperty(name).EnumerateArray().Select(f => f.ValueKind == JsonValueKind.Null ? (decimal?)null : Math.Round(f.GetDecimal(), places, MidpointRounding.AwayFromZero))];
        return figures.Length == count && figures.All(f => f is null || (f >= least && f <= most)) ? figures : throw new FormatException();
    }
}
