using System.Text.Json;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// Compute tools (ADR-0009 Wave 1) — server-side aggregation so the model reasons
/// over derived numbers instead of doing maths over raw rows.
/// </summary>
public sealed class GetDayRollupTool : LumenToolBase
{
    private readonly LumenAnalyticsService _analytics;
    public GetDayRollupTool(LumenAnalyticsService analytics, ITimezoneSessionService tz) : base(tz) => _analytics = analytics;

    public override string Name => "get_day_rollup";
    public override string Description =>
        "Per-day totals over a range — one row per local day with feeds, breastfeeds, bottle mL, naps, total sleep "
        + "minutes, longest sleep stretch, and solid meals. Use this for trends / 'per day' / day-by-day comparisons "
        + "instead of fetching raw rows.";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        return J(await _analytics.GetDayRollupAsync(f, t));
    }
}

public sealed class GetGrowthPercentilesTool : LumenToolBase
{
    private readonly LumenAnalyticsService _analytics;
    public GetGrowthPercentilesTool(LumenAnalyticsService analytics, ITimezoneSessionService tz) : base(tz) => _analytics = analytics;

    public override string Name => "get_growth_percentiles";
    public override string Description =>
        "Latest weight, height and head circumference with their WHO centiles for the baby's age. Use for "
        + "'what centile / percentile', 'how is the baby growing', or any growth question.";

    public override string ParametersSchemaJson => """{"type":"object","properties":{}}""";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
        => J(await _analytics.GetGrowthPercentilesAsync());
}

public sealed class GetHealthSummaryTool : LumenToolBase
{
    private readonly LumenAnalyticsService _analytics;
    public GetHealthSummaryTool(LumenAnalyticsService analytics, ITimezoneSessionService tz) : base(tz) => _analytics = analytics;

    public override string Name => "get_health_summary";
    public override string Description =>
        "A comprehensive one-shot summary for a GP / child-health-nurse visit over a range: growth + centiles, "
        + "feeding pattern, sleep, solids + foods introduced, reactions, medications, and milestone events. For a "
        + "check-up pass a wide range (e.g. the last 1-3 months).";

    public override async Task<string> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        var (f, t) = ParseRange(args);
        return J(await _analytics.GetHealthSummaryAsync(f, t));
    }
}
