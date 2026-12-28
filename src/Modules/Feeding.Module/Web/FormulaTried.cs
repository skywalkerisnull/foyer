using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>The guide with settings that aren't saved: the same sums as the API's, which has no way to ask. A test holds them together.</summary>
internal static class FormulaTried
{
    /// <summary>What a try sends, and nothing else of the form.</summary>
    public const string Sent = "weight_kg,age_months,schedule,feeds_per_day,hours_between_feeds,adjustment_percent,round_to_ml,suggest,asks_expressed,adjust_expressed";

    public static FormulaGuide With(this FormulaGuide guide, FormulaSettings settings)
    {
        guide = guide.Clone();
        var was = guide.Settings.AdjustExpressed;
        guide.Settings = settings = settings.Clone();
        if (!settings.HasAdjustExpressed) settings.AdjustExpressed = was;
        if (settings.HasHoursBetweenFeeds) guide.Settings.FeedsPerDay = (double)(24 / (decimal)settings.HoursBetweenFeeds);
        if (guide.State != FormulaGuideState.Ready) return guide;
        var day = (decimal)guide.WeightKg * guide.MlPerKg * (1 + settings.AdjustmentPercent / 100m);
        guide.MlPerDay = (int)decimal.Round(day, MidpointRounding.AwayFromZero);
        guide.MlPerFeed = ForAFeed(day);
        guide.ExpressedMlPerFeed = settings.AdjustExpressed ? guide.MlPerFeed : ForAFeed((decimal)guide.WeightKg * guide.MlPerKg);
        return guide;

        int ForAFeed(decimal amount) => (int)decimal.Round(amount / (decimal)guide.Settings.FeedsPerDay / settings.RoundToMl, MidpointRounding.AwayFromZero) * settings.RoundToMl;
    }

    /// <summary>What the API would refuse, in its words.</summary>
    public static void Check(FormulaSettings s, Dictionary<string, string> wrong)
    {
        if (s.HasHoursBetweenFeeds ? s.HoursBetweenFeeds is not (>= 1 and <= 24) : s.FeedsPerDay is not (>= 1 and <= 24))
            wrong.TryAdd(s.HasHoursBetweenFeeds ? "hours_between_feeds" : "feeds_per_day", s.HasHoursBetweenFeeds ? "Use 1 to 24 hours." : "Use 1 to 24 feeds.");
        if (s.AdjustmentPercent is not (>= -50 and <= 50)) wrong.TryAdd("adjustment_percent", "Use -50 to 50.");
        if (s.RoundToMl is not (1 or 5 or 10)) wrong.TryAdd("round_to_ml", "Choose 1, 5 or 10 mL.");
    }

    /// <summary>The form shows a tenth of a feed, so less than that isn't a change.</summary>
    public static bool Same(FormulaSettings a, FormulaSettings b) =>
        a.HasHoursBetweenFeeds == b.HasHoursBetweenFeeds && (a.HasHoursBetweenFeeds ? a.HoursBetweenFeeds == b.HoursBetweenFeeds : Math.Abs(a.FeedsPerDay - b.FeedsPerDay) < 0.051)
        && (a.AdjustmentPercent, a.RoundToMl, a.Suggest, a.AdjustExpressed) == (b.AdjustmentPercent, b.RoundToMl, b.Suggest, b.AdjustExpressed);
}
