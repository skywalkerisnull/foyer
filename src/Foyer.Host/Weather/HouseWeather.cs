using System.Globalization;
using System.Text.Json;
using Foyer.Host.Connections;
using Foyer.Host.Data;

namespace Foyer.Host.Weather;

/// <summary>One fetch: the hours, the days a forecast gives whole, what to say about it, and which of the two it has but didn't give this time.</summary>
internal sealed record Fetched(IReadOnlyList<WeatherHourEntity> Hours, IReadOnlyList<WeatherDayEntity> Days, string? Credit = null, string Trouble = "", bool HoursFailed = false, bool DaysFailed = false);

internal sealed record Thing(string Id, string Name);

/// <summary>What Home Assistant has that the weather can come from.</summary>
internal sealed record HouseOffer(string Name, short? LatitudeTenths, short? LongitudeTenths, short? ElevationM, IReadOnlyList<Thing> Weathers, IReadOnlyList<Thing> Rain, IReadOnlyList<Thing> Wind,
    IReadOnlyList<Thing> Temperature, IReadOnlyList<Thing> Humidity);

/// <summary>
/// The weather from the household's own Home Assistant: a forecast from the weather entity an adult chose, and what sensors at home have measured. Only reads, and asks for forecasts; the one thing that goes
/// out of the house is what Open-Meteo is asked, when an adult has said to fill in with it.
/// </summary>
internal sealed class HouseWeather(HomeAssistantLink house, OpenMeteo openMeteo, IZones zones, ISettings settings, ILogger<HouseWeather> log)
{
    /// <summary>How much of its sensors' past is read each time, so a fetch that was missed is made up for.</summary>
    private const int HoursBack = 24;

    // How long before one is said to be silent. Rain can be weeks apart, and a gauge may say nothing between.
    private static readonly TimeSpan Silent = TimeSpan.FromHours(12), SilentGauge = TimeSpan.FromDays(7);

    public async Task<HouseOffer> OfferAsync(CancellationToken ct)
    {
        using var config = await AskAsync(() => house.ConfigAsync(ct));
        using var states = await AskAsync(() => house.StatesAsync(ct));
        var all = states is null || states.RootElement.ValueKind != JsonValueKind.Array ? [] : states.RootElement.EnumerateArray()
            .Select(s => (Id: HouseRules.Text(s, "entity_id") ?? "", About: s.TryGetProperty("attributes", out var about) ? about : default)).Where(s => HomeAssistantLink.IsEntity(s.Id)).ToList();
        IReadOnlyList<Thing> Of(Func<string, JsonElement, bool> wanted) => [.. all.Where(s => wanted(s.Id, s.About)).Select(s => new Thing(s.Id, HouseRules.Text(s.About, "friendly_name") is { Length: > 0 } name ? name : s.Id)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Take(300)];
        IReadOnlyList<Thing> Sensors(string kind, Func<string?, Func<decimal, decimal>?> unit, bool counts = false) => Of((id, about) =>
            id.StartsWith("sensor.", StringComparison.Ordinal) && HouseRules.Text(about, "device_class") == kind && unit(HouseRules.Text(about, "unit_of_measurement")) is not null && (!counts || HouseRules.Text(about, "state_class") is "total" or "total_increasing"));
        var home = config?.RootElement ?? default;
        double? Number(string name) => home.ValueKind == JsonValueKind.Object && home.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out var v) ? v : null;
        var (latitude, longitude, height) = (Number("latitude"), Number("longitude"), Number("elevation"));
        var there = latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180 && (latitude, longitude) != (0, 0);
        return new(HouseRules.Text(home, "location_name") is { Length: > 0 } called ? called : "Home",
            there ? WeatherRules.Tenths(latitude!.Value) : null, there ? WeatherRules.Tenths(longitude!.Value) : null, there && height is >= 0 and <= 5000 ? WeatherRules.Height((int)height) : null,
            Of((id, about) => id.StartsWith("weather.", StringComparison.Ordinal) && HouseRules.Celsius(HouseRules.Text(about, "temperature_unit")) is not null),
            Sensors("precipitation", HouseRules.Millimetres, counts: true), Sensors("wind_speed", HouseRules.KilometresAnHour), Sensors("temperature", HouseRules.Celsius), Sensors("humidity", HouseRules.Percent));
    }

    public async Task<Fetched> FetchAsync(WeatherPlaceEntity place, DateTimeOffset now, CancellationToken ct)
    {
        // What's wrong is kept for everyone, so it's said as the home says times.
        using var words = Wording.For(settings, Whom.Home);
        var entity = place.HouseWeather!;
        using var state = await AskAsync(() => house.AboutAsync(entity, ct)) ?? throw new NoWeatherException($"Home Assistant doesn't have {entity} any more. Choose another.");
        var about = state.RootElement.TryGetProperty("attributes", out var a) ? a : default;
        if (HouseRules.Text(state.RootElement, "state") is "unavailable") throw new NoWeatherException($"Home Assistant has nothing from {entity} at the moment.");
        // One that has no forecast of a kind says so with an error, and so does one that couldn't get it this time: which it is, what it can do says (1 for days, 2 for hours).
        var can = about.ValueKind == JsonValueKind.Object && about.TryGetProperty("supported_features", out var features) && features.TryGetInt32(out var bits) ? bits : 0;
        using var hourly = await AskAsync(() => house.ForecastAsync(entity, "hourly", ct));
        using var daily = await AskAsync(() => house.ForecastAsync(entity, "daily", ct));
        var (hours, days) = (HouseRules.Hours(Forecast(hourly, entity), about, now), HouseRules.Days(Forecast(daily, entity), about, zones.Home));
        var (noHours, noDays) = (hours.Count == 0 && (can & 2) != 0, days.Count == 0 && (can & 1) != 0);
        if (hours.Count == 0 && days.Count == 0 && (noHours || noDays)) throw new NoWeatherException($"Home Assistant didn't give {entity}'s forecast this time.");
        if (!HouseRules.ForNow(hours, days, now, WeatherRules.DayOf(now, zones.Home))) throw new NoWeatherException($"{entity}'s forecast isn't for now: it may have stopped.");
        if (hours.All(h => h.TemperatureC is null) && days.All(d => d.MaxC is null)) throw new NoWeatherException($"{entity} has no forecast Foyer can read.");

        var (measured, gone, silent) = await MeasuredAsync(place, now, ct);
        List<string> said = [];
        if (gone.Count > 0) said.Add($"Home Assistant has nothing from {string.Join(" or ", gone)}, so what was forecast is used instead.");
        if (silent.Count > 0) said.Add($"{string.Join(", and ", silent)}, so what was forecast is used instead.");
        IReadOnlyList<WeatherHourEntity> filled = [];
        if (place.FillIn)
        {
            try
            {
                filled = await openMeteo.ForecastAsync(place, now, ct);
            }
            catch (NoWeatherException ex)
            {
                log.LogWarning(ex, "Nothing to fill in with: {Why}", ex.Message);
                said.Add("Open-Meteo isn't answering, so nothing is filled in.");
            }
        }

        if (noHours || noDays) said.Insert(0, $"Home Assistant didn't give {entity}'s forecast by the {(noHours ? "hour" : "day")} this time, so {(filled.Count > 0 ? "Open-Meteo's is used" : "the one before is kept")}.");
        var trouble = string.Join(' ', said);
        return new(HouseRules.Merge(measured, hours, filled), days, HouseRules.Text(about, "attribution") is { Length: > 0 } credit ? credit[..Math.Min(credit.Length, 200)] : null, trouble[..Math.Min(trouble.Length, 300)], noHours && filled.Count == 0, noDays && filled.Count == 0);
    }

    private static JsonElement Forecast(JsonDocument? answer, string entity) =>
        answer is not null && answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("service_response", out var said) && said.ValueKind == JsonValueKind.Object
        && said.TryGetProperty(entity, out var its) && its.ValueKind == JsonValueKind.Object && its.TryGetProperty("forecast", out var forecast) ? forecast : default;

    /// <summary>What the chosen sensors measured in each of the last hours, those there's nothing from, and those that haven't reported for a long time.</summary>
    private async Task<(IReadOnlyList<WeatherHourEntity> Hours, List<string> Gone, List<string> Silent)> MeasuredAsync(WeatherPlaceEntity place, DateTimeOffset now, CancellationToken ct)
    {
        var (last, gone, silent) = (HouseRules.Hour(now), new List<string>(), new List<string>());
        var from = last.AddHours(-HoursBack);
        async Task<IReadOnlyList<Reading>> OfAsync(string? sensor, Func<string?, Func<decimal, decimal>?> unit, TimeSpan patience)
        {
            if (sensor is null) return [];
            using var state = await AskAsync(() => house.AboutAsync(sensor, ct));
            var convert = state is not null && state.RootElement.TryGetProperty("attributes", out var about) ? unit(HouseRules.Text(about, "unit_of_measurement")) : null;
            using var past = convert is null ? null : await AskAsync(() => house.HistoryAsync(sensor, from, ct));
            IReadOnlyList<Reading> readings = past is null ? [] : HouseRules.Readings(past.RootElement, convert!);
            if (readings.All(r => r.Value is null)) gone.Add(sensor);
            if (state is null || HouseRules.Reported(state.RootElement) is not { } reported) return readings;
            if (now - reported > patience && !gone.Contains(sensor)) silent.Add($"{sensor} hasn't reported since {TimeZoneInfo.ConvertTime(reported, zones.Home).ToString("d MMMM 'at' " + Wording.Time, CultureInfo.GetCultureInfo("en-AU"))}");
            return HouseRules.Heard(readings, reported, now);
        }

        var (rain, wind, gust) = (await OfAsync(place.RainSensor, HouseRules.Millimetres, SilentGauge), await OfAsync(place.WindSensor, HouseRules.KilometresAnHour, Silent), await OfAsync(place.GustSensor, HouseRules.KilometresAnHour, Silent));
        var (temperature, humidity) = (await OfAsync(place.TemperatureSensor, HouseRules.Celsius, Silent), await OfAsync(place.HumiditySensor, HouseRules.Percent, Silent));
        return ([.. Enumerable.Range(1, HoursBack).Select(h => from.AddHours(h)).Select(at => new WeatherHourEntity
        {
            At = at, TemperatureC = HouseRules.Kept(HouseRules.AsOf(temperature, at), -60, 60, 1), HumidityPct = (short?)HouseRules.Kept(HouseRules.AsOf(humidity, at), 0, 100, 0),
            RainMm = HouseRules.Kept(HouseRules.Rise(rain, at), 0, 500, 2), WindKmh = HouseRules.Kept(HouseRules.Mean(wind, at), 0, 500, 1), GustKmh = HouseRules.Kept(HouseRules.Most(gust, at), 0, 500, 1),
        }).Where(h => h.TemperatureC is not null || h.HumidityPct is not null || h.RainMm is not null || h.WindKmh is not null || h.GustKmh is not null)], gone, silent);
    }

    private static async Task<JsonDocument?> AskAsync(Func<Task<JsonDocument?>> ask)
    {
        try
        {
            return await ask();
        }
        catch (ConnectionException ex)
        {
            throw new NoWeatherException(ex.Again ? "Home Assistant doesn't accept Foyer's token any more. Connect it again." : ex.OnlyThis ? "Home Assistant isn't connected to Foyer any more." : "Home Assistant isn't answering.", inner: ex);
        }
    }
}
