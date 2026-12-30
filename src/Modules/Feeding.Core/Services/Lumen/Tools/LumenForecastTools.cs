using System.Text.Json;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// Forecasting tools (ADR-0009 Wave 2). Deterministic predictions from the baby's
/// own history — the model narrates, it does NOT compute the forecast itself.
/// </summary>
public sealed class ForecastTool : LumenToolBase
{
    private readonly LumenForecastService _forecast;
    public ForecastTool(LumenForecastService forecast, ITimezoneSessionService tz) : base(tz) => _forecast = forecast;

    public override string Name => "forecast";
    public override string Description =>
        "Predict the next event from the baby's own logged pattern (median + range, with current state + sample "
        + "size). Use for any 'when will / how long / when should' question. types: next_feed, sleep_duration "
        + "(how long the baby will sleep / when they'll wake if asleep now), next_sleep (when they're due to go down), bedtime. "
        + "If samples are thin it returns no number — relay that + the age norm; never invent a figure.";

    public override string ParametersSchemaJson => """
        {"type":"object","required":["type"],"properties":{
          "type":{"type":"string","enum":["next_feed","sleep_duration","next_sleep","bedtime"],"description":"What to forecast."}
        }}
        """;

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var type = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("type", out var t) ? t.GetString() : null;
        return J(await _forecast.ForecastAsync(type));
    }
}

public sealed class GetRhythmTool : LumenToolBase
{
    private readonly LumenForecastService _forecast;
    public GetRhythmTool(LumenForecastService forecast, ITimezoneSessionService tz) : base(tz) => _forecast = forecast;

    public override string Name => "get_rhythm";
    public override string Description =>
        "The baby's typical rhythm over the recent weeks (median + IQR): feed interval, nap duration, awake/wake "
        + "window, and night-sleep length. Use for 'what's the baby's usual feed gap / nap length / wake window'.";

    public override string ParametersSchemaJson => """{"type":"object","properties":{}}""";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
        => J(await _forecast.GetRhythmAsync());
}
