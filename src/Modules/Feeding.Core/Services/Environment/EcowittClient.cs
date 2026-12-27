using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.Ambient;

/// <summary>One sensor reading parsed from the Ecowitt gateway. Channel 0 = the gateway's own indoor sensor.</summary>
public sealed record EcowittReading(int Channel, string Name, decimal TemperatureCelsius, int? HumidityPercent);

public interface IEcowittClient
{
    Task<IReadOnlyList<EcowittReading>> GetReadingsAsync(CancellationToken ct = default);
}

/// <summary>
/// Typed client over the Ecowitt gateway's local HTTP API
/// (<c>/get_livedata_info</c>) — LAN-only, no auth, no cloud. Parses the
/// multi-channel WH31 sensors (<c>ch_aisle</c>) + the gateway indoor sensor
/// (<c>wh25</c>), normalising to °C (the gateway can report °C or °F).
/// </summary>
public sealed class EcowittClient : IEcowittClient
{
    private readonly HttpClient _http;
    private readonly ILogger<EcowittClient> _logger;

    public EcowittClient(HttpClient http, ILogger<EcowittClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<IReadOnlyList<EcowittReading>> GetReadingsAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync("/get_livedata_info", ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var readings = new List<EcowittReading>();

        // Gateway's own indoor sensor → channel 0.
        if (root.TryGetProperty("wh25", out var wh25) && wh25.ValueKind == JsonValueKind.Array)
            foreach (var w in wh25.EnumerateArray())
                if (ParseTemp(Str(w, "intemp"), Str(w, "unit")) is { } tc)
                    readings.Add(new EcowittReading(0, "Indoor (gateway)", tc, ParseHumidity(Str(w, "inhumi"))));

        // Multi-channel WH31 temp/humidity sensors.
        if (root.TryGetProperty("ch_aisle", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var c in arr.EnumerateArray())
            {
                if (!int.TryParse(Str(c, "channel"), out var ch)) continue;
                if (ParseTemp(Str(c, "temp"), Str(c, "unit")) is not { } tc) continue;
                readings.Add(new EcowittReading(ch, (Str(c, "name") ?? $"Channel {ch}").Trim(), tc, ParseHumidity(Str(c, "humidity"))));
            }

        return readings;
    }

    private static string? Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal? ParseTemp(string? val, string? unit)
    {
        if (!decimal.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out var t)) return null;
        if (string.Equals(unit, "F", StringComparison.OrdinalIgnoreCase)) t = Math.Round((t - 32m) * 5m / 9m, 1);
        return t;
    }

    private static int? ParseHumidity(string? val)
    {
        if (string.IsNullOrWhiteSpace(val)) return null;
        var digits = new string(val.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var h) ? h : null;
    }
}
