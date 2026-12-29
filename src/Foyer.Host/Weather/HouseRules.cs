using System.Globalization;
using System.Text.Json;
using Foyer.Host.Data;

namespace Foyer.Host.Weather;

/// <summary>What something in Home Assistant measured, from this moment until the next. Null: it couldn't say.</summary>
internal readonly record struct Reading(DateTimeOffset At, decimal? Value);

/// <summary>What Home Assistant answers, as Foyer keeps it (ADR-0015). What isn't there, isn't a number or can't be is null, never nought.</summary>
internal static class HouseRules
{
    private static readonly string[] Compass = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];

    // The units Home Assistant allows, but for the Beaufort scale: a step of it is a range of winds. Null for one that isn't known.
    public static Func<decimal, decimal>? Celsius(string? unit) => unit switch { "°C" => v => v, "°F" => v => (v - 32) * 5 / 9, "K" => v => v - 273.15m, _ => null };
    public static Func<decimal, decimal>? Percent(string? unit) => unit == "%" ? v => v : null;
    public static Func<decimal, decimal>? Millimetres(string? unit) => unit switch { "mm" => v => v, "cm" => v => v * 10, "in" => v => v * 25.4m, _ => null };
    public static Func<decimal, decimal>? KilometresAnHour(string? unit) => unit switch
    {
        "km/h" => v => v, "m/s" => v => v * 3.6m, "mph" => v => v * 1.609344m, "kn" => v => v * 1.852m, "ft/s" => v => v * 1.09728m, "m/min" => v => v * 0.06m, "mm/s" => v => v * 0.0036m, "in/s" => v => v * 0.09144m, _ => null,
    };

    /// <summary>
    /// A forecast by the hour. An entry's temperature and wind are of its time; its rain and gusts are what's expected from then on, and Foyer keeps those with the hour that's ending. It stops where the entries
    /// stop being an hour apart, since three hours' rain isn't one hour's.
    /// </summary>
    public static IReadOnlyList<WeatherHourEntity> Hours(JsonElement forecast, JsonElement about, DateTimeOffset now)
    {
        var (degrees, wind, rain) = (Celsius(Text(about, "temperature_unit")), KilometresAnHour(Text(about, "wind_speed_unit")), Millimetres(Text(about, "precipitation_unit")));
        var hours = new SortedDictionary<DateTimeOffset, WeatherHourEntity>();
        WeatherHourEntity At(DateTimeOffset at) => hours.TryGetValue(at, out var there) ? there : hours[at] = new() { At = at, Forecast = at > now };
        var entries = Entries(forecast);
        for (var i = 0; i < entries.Count; i++)
        {
            var (at, said) = entries[i];
            if (i > 0 && at - entries[i - 1].At != TimeSpan.FromHours(1)) break;
            var (hour, next) = (At(at), At(at.AddHours(1)));
            hour.TemperatureC = Figure(said, "temperature", degrees, -60, 60, 1);
            hour.HumidityPct = (short?)Figure(said, "humidity", v => v, 0, 100, 0);
            hour.DewPointC = Figure(said, "dew_point", degrees, -80, 60, 1);
            hour.WindKmh = hour.ForecastWindKmh = Figure(said, "wind_speed", wind, 0, 500, 1);
            hour.WindFromDeg = Bearing(said);
            hour.CloudPct = (short?)Figure(said, "cloud_coverage", v => v, 0, 100, 0);
            next.RainMm = Figure(said, "precipitation", rain, 0, 500, 2);
            next.RainChancePct = (short?)Figure(said, "precipitation_probability", v => v, 0, 100, 0);
            next.GustKmh = Figure(said, "wind_gust_speed", wind, 0, 500, 1);
        }

        // The one after the last has only what fell before it, and nothing at all in most.
        return [.. hours.Values.Where(h => h.TemperatureC is not null || h.RainMm is not null || h.WindKmh is not null)];
    }

    /// <summary>A forecast by the day.</summary>
    public static IReadOnlyList<WeatherDayEntity> Days(JsonElement forecast, JsonElement about, TimeZoneInfo zone)
    {
        var (degrees, wind, rain) = (Celsius(Text(about, "temperature_unit")), KilometresAnHour(Text(about, "wind_speed_unit")), Millimetres(Text(about, "precipitation_unit")));
        return [.. Entries(forecast).DistinctBy(e => WeatherRules.DayOf(e.At, zone)).Select(e => new WeatherDayEntity
        {
            Day = WeatherRules.DayOf(e.At, zone), MinC = Figure(e.Said, "templow", degrees, -60, 60, 1), MaxC = Figure(e.Said, "temperature", degrees, -60, 60, 1), RainMm = Figure(e.Said, "precipitation", rain, 0, 2000, 2),
            GustKmh = Figure(e.Said, "wind_gust_speed", wind, 0, 500, 1), Forecast = true,
        })];
    }

    /// <summary>What something was over time, oldest first, as its history has it.</summary>
    public static IReadOnlyList<Reading> Readings(JsonElement history, Func<decimal, decimal> convert) =>
        [.. (history.ValueKind == JsonValueKind.Array ? history.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Array).SelectMany(s => s.EnumerateArray()) : [])
            .Select(s => (At: Moment(s, "last_changed"), Said: Text(s, "state"))).Where(s => s.At is not null)
            .Select(s => new Reading(s.At!.Value, decimal.TryParse(s.Said, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && Math.Abs(v) < 1_000_000 ? convert(v) : null)).OrderBy(r => r.At)];

    /// <summary>When something last reported. Older versions say only when it last changed in any way.</summary>
    public static DateTimeOffset? Reported(JsonElement state) => Moment(state, "last_reported") ?? Moment(state, "last_updated");

    /// <summary>
    /// What it said, up to when it last reported. Home Assistant keeps the last thing it heard for as long as nothing more comes, so without this a gauge with a flat battery says there's no rain. A few quiet hours put
    /// in doubt everything since: some report only a change, and a dry spell looks the same.
    /// </summary>
    public static IReadOnlyList<Reading> Heard(IReadOnlyList<Reading> readings, DateTimeOffset reported, DateTimeOffset now) =>
        now - reported <= Doubted ? readings : [.. readings.Where(r => r.At <= reported), new(reported, null)];

    public static readonly TimeSpan Doubted = TimeSpan.FromHours(3);

    /// <summary>Whether a forecast has now in it. Many begin with the next hour, and in the evening with tomorrow.</summary>
    public static bool ForNow(IReadOnlyList<WeatherHourEntity> hours, IReadOnlyList<WeatherDayEntity> days, DateTimeOffset now, DateOnly today) =>
        (hours.Count == 0 || (hours[0].At <= now.AddHours(3) && hours[^1].At > now)) && (days.Count == 0 || days.Any(d => d.Day == today || d.Day == today.AddDays(1)));

    /// <summary>What it was as each hour struck.</summary>
    public static decimal? AsOf(IReadOnlyList<Reading> readings, DateTimeOffset at) => readings.LastOrDefault(r => r.At <= at).Value;

    /// <summary>The strongest in the hour before.</summary>
    public static decimal? Most(IReadOnlyList<Reading> readings, DateTimeOffset until) => Within(readings, until).Max(w => w.Value);

    /// <summary>Its average over the hour before, or null when it couldn't say for half of it.</summary>
    public static decimal? Mean(IReadOnlyList<Reading> readings, DateTimeOffset until)
    {
        var known = Within(readings, until).Where(w => w.Value is not null).ToList();
        var minutes = known.Sum(w => (decimal)w.For.TotalMinutes);
        return minutes >= 30 ? known.Sum(w => w.Value!.Value * (decimal)w.For.TotalMinutes) / minutes : null;
    }

    /// <summary>What a gauge that counts up rose by in the hour before. A smaller number is a new start, as Home Assistant itself takes it, unless it's less than a tenth smaller, which is noise.
    /// What fell while it was away is counted when it's back, so the hours between are nought, and nobody fills them in as well.</summary>
    public static decimal? Rise(IReadOnlyList<Reading> readings, DateTimeOffset until)
    {
        var from = until.AddHours(-1);
        var had = readings.LastOrDefault(r => r.At <= from && r.Value is not null).Value;
        if (Within(readings, until).All(w => w.Value is null)) return had is not null && readings.Any(r => r.At > until && r.Value is not null) ? 0 : null;
        // It was there already, and nobody knows since when.
        if (had is null && readings.Any(r => r.At <= from)) return null;
        var fell = 0m;
        foreach (var now in readings.Where(r => r.At > from && r.At <= until && r.Value is not null).Select(r => r.Value!.Value))
        {
            if (had is { } before) fell += now >= before ? now - before : now < before * 0.9m ? now : 0;
            had = now;
        }

        return had is null ? null : fell;
    }

    /// <summary>For each hour and figure, the first that has it. The later sources are the lesser ones.</summary>
    public static IReadOnlyList<WeatherHourEntity> Merge(params IReadOnlyList<WeatherHourEntity>[] sources) =>
        [.. sources.SelectMany(s => s).GroupBy(h => h.At).OrderBy(h => h.Key).Select(all => new WeatherHourEntity
        {
            At = all.Key, Forecast = all.First().Forecast, TemperatureC = First(all, h => h.TemperatureC), HumidityPct = First(all, h => h.HumidityPct), DewPointC = First(all, h => h.DewPointC), RainMm = First(all, h => h.RainMm),
            RainChancePct = First(all, h => h.RainChancePct), WindKmh = First(all, h => h.WindKmh), ForecastWindKmh = First(all, h => h.ForecastWindKmh), GustKmh = First(all, h => h.GustKmh), WindFromDeg = First(all, h => h.WindFromDeg), CloudPct = First(all, h => h.CloudPct),
            Et0Mm = First(all, h => h.Et0Mm), SoilC = First(all, h => h.SoilC),
        })];

    private static T? First<T>(IEnumerable<WeatherHourEntity> all, Func<WeatherHourEntity, T?> of) where T : struct => all.Select(of).FirstOrDefault(v => v is not null);

    /// <summary>What was in force in the hour before, and for how long.</summary>
    private static IReadOnlyList<(decimal? Value, TimeSpan For)> Within(IReadOnlyList<Reading> readings, DateTimeOffset until)
    {
        var from = until.AddHours(-1);
        var held = readings.Select((r, i) => (r.Value, Begins: r.At < from ? from : r.At, Ends: i + 1 < readings.Count && readings[i + 1].At < until ? readings[i + 1].At : until)).Where(h => h.Ends > h.Begins).ToList();
        return [.. held.Select(h => (h.Value, h.Ends - h.Begins))];
    }

    /// <summary>In order, each hour once. A place half an hour off the clock gives its half hours: they're taken as the hour before.</summary>
    private static List<(DateTimeOffset At, JsonElement Said)> Entries(JsonElement forecast) =>
        [.. (forecast.ValueKind == JsonValueKind.Array ? forecast.EnumerateArray() : Enumerable.Empty<JsonElement>()).Select(e => (At: Moment(e, "datetime"), Said: e)).Where(e => e.At is not null)
            .Select(e => (At: Hour(e.At!.Value), e.Said)).OrderBy(e => e.At).DistinctBy(e => e.At).Take(1000)];

    public static DateTimeOffset Hour(DateTimeOffset at) => new(at.UtcTicks - (at.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);

    public static string? Text(JsonElement from, string name) => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Moment(JsonElement from, string name) =>
        DateTimeOffset.TryParse(Text(from, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year is > 2000 and < 2200 ? at : null;

    private static decimal? Figure(JsonElement from, string name, Func<decimal, decimal>? convert, decimal least, decimal most, int places) =>
        convert is not null && from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var said) && said.ValueKind == JsonValueKind.Number && said.TryGetDecimal(out var v) && Math.Abs(v) < 1_000_000
            ? Kept(convert(v), least, most, places) : null;

    public static decimal? Kept(decimal? figure, decimal least, decimal most, int places) => figure is { } f && f >= least && f <= most ? Math.Round(f, places, MidpointRounding.AwayFromZero) : null;

    /// <summary>Degrees, or a point of the compass.</summary>
    private static short? Bearing(JsonElement from) => Text(from, "wind_bearing") is { } point
        ? Array.IndexOf(Compass, point.ToUpperInvariant()) is >= 0 and var i ? (short)Math.Round(i * 22.5m, MidpointRounding.AwayFromZero) : null : (short?)Figure(from, "wind_bearing", v => v, 0, 360, 0);
}
