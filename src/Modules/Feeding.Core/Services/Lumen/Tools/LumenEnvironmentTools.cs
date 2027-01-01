using System.Text.Json;
using Feeding.Services.Ambient;
using Microsoft.Extensions.Options;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// Read tool over the captured ambient sensor data (ADR-0009). Gives Lumen the
/// current per-room temperature/humidity and the nursery's daily temperature so
/// it can answer "how warm is the nursery" and correlate room temp with sleep.
/// </summary>
public sealed class GetEnvironmentTool : LumenToolBase
{
    private readonly EnvironmentService _env;
    private readonly int? _nurseryChannel;

    public GetEnvironmentTool(EnvironmentService env, IOptionsMonitor<EcowittOptions> options, ITimezoneSessionService tz) : base(tz)
    {
        _env = env;
        _nurseryChannel = options.CurrentValue.NurseryChannel;
    }

    public override string Name => "get_environment";
    public override string Description =>
        "Ambient room conditions from the home sensors: the latest temperature (°C) + humidity per room now, plus "
        + "the nursery's per-day temperature (avg/min/max) over a window — for 'how warm is the nursery' and to "
        + "correlate room temperature with sleep. Defaults to the last 7 days.";

    public override string ParametersSchemaJson => RangeSchema;

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (pf, pt) = ParseRange(args);
        var hasFrom = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("from", out _);
        var from = hasFrom ? pf : pt.AddDays(-7);

        var latest = await _env.GetLatestPerChannelAsync();

        object? nurseryDaily = null;
        if (_nurseryChannel is { } nch)
        {
            var series = await _env.GetReadingsInRangeAsync(from, pt, nch);
            nurseryDaily = series
                .GroupBy(r => Tz.ConvertUtcToUserLocal(r.RecordedAt).Date)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    date = g.Key.ToString("dd/MM/yyyy"),
                    avgC = Math.Round(g.Average(x => x.TemperatureCelsius), 1),
                    minC = g.Min(x => x.TemperatureCelsius),
                    maxC = g.Max(x => x.TemperatureCelsius),
                    samples = g.Count(),
                })
                .ToList();
        }

        return J(new
        {
            nurseryChannel = _nurseryChannel,
            now = latest.Select(r => new
            {
                room = r.SensorName,
                channel = r.Channel,
                tempC = r.TemperatureCelsius,
                humidity = r.HumidityPercent,
                isNursery = _nurseryChannel.HasValue && r.Channel == _nurseryChannel,
                at = Local(r.RecordedAt),
            }),
            nurseryDaily,
        });
    }
}
