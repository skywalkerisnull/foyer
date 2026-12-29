using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Data;
using Feeding.Models.Measurements;
using Feeding.Services;
using Feeding.Services.Ui;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using FormulaSettings = Feeding.Contracts.V1.FormulaSettings;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member), NeedsFeature(Switches.Formula)]
internal sealed class FormulaGuideGrpcService(Records records, FormulaSettingsService saved, BabyProfileService profile, IDbContextFactory<FeedingContext> contexts) : FormulaGuideService.FormulaGuideServiceBase
{
    private const int UsualFeeds = 7;

    public override async Task<GetFormulaGuideResponse> GetFormulaGuide(GetFormulaGuideRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        problems.Unless(!request.HasWeightKg || request.WeightKg is >= 0.3 and <= 40, "weight_kg", "Use 0.3 to 40 kg.");
        problems.Unless(!request.HasAgeMonths || request.AgeMonths is >= 0 and <= 60, "age_months", "Use 0 to 60 months.");
        var zone = TimeZoneInfo.Utc;
        problems.Unless(request.TimeZone.Length == 0 || LocalTimes.TryZone(request.TimeZone, out zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        problems.ThrowIfAny();

        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var weights = await db.Measurements.AsNoTracking().Where(m => m.MeasurementType == "Weight" || m.MeasurementType == "Growth").OrderByDescending(m => m.DateTime).ThenByDescending(m => m.Id).Take(2).ToListAsync(context.CancellationToken);
        var today = LocalTimes.DayOf(records.Now, zone);
        var birth = (await profile.GetAsync()).DateOfBirth;
        var first = await db.Measurements.Where(m => m.MeasurementType != "Sleep").MinAsync(m => (DateTime?)m.DateTime, context.CancellationToken);
        var born = birth ?? LocalTimes.DayOf(first ?? records.Now, zone);
        var guide = new FormulaGuide { AgeMonths = request.HasAgeMonths ? request.AgeMonths : Months(born, today), BirthDate = birth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Settings = ToContract(await saved.GetSettingsAsync()) };
        if (request.HasWeightKg) guide.WeightKg = request.WeightKg;
        else if (weights is [var weighed, ..]) (guide.WeightKg, guide.WeighedTime) = (MeasurementGrpcService.ToContract(weighed).WeightKg, weighed.DateTime.ToTimestamp());

        guide.State = guide.WeightKg == 0 ? FormulaGuideState.NoWeight
            : guide.AgeMonths >= 12 ? FormulaGuideState.TooOld
            // "0 months" is what a newborn is said to be as well.
            : (!request.HasAgeMonths || request.AgeMonths == 0 && (birth ?? (object?)first) is not null) && today.DayNumber - born.DayNumber < 5 ? FormulaGuideState.FirstDays
            : !Fits(guide.WeightKg, guide.AgeMonths) || !request.HasWeightKg && weights is [var last, var before] && !Follows(last, before) ? FormulaGuideState.CheckWeight : FormulaGuideState.Ready;
        if (guide.State == FormulaGuideState.Ready)
        {
            // "Your guide to the first 12 months", Children's Health Queensland, June 2026, page 68: 150 mL/kg a day to 3 months, 120 to 6 and 100 to 12.
            guide.MlPerKg = guide.AgeMonths switch { < 3 => 150, < 6 => 120, _ => 100 };
            var day = (decimal)guide.WeightKg * guide.MlPerKg * (1 + guide.Settings.AdjustmentPercent / 100m);
            guide.MlPerDay = (int)decimal.Round(day, MidpointRounding.AwayFromZero);
            guide.MlPerFeed = ForAFeed(day, guide.Settings);
            guide.ExpressedMlPerFeed = guide.Settings.AdjustExpressed ? guide.MlPerFeed : ForAFeed((decimal)guide.WeightKg * guide.MlPerKg, guide.Settings);
        }

        return new() { Guide = guide };
    }

    [Authorize(Policy = FeedingPolicies.Medicines)]
    public override async Task<UpdateFormulaSettingsResponse> UpdateFormulaSettings(UpdateFormulaSettingsRequest request, ServerCallContext context)
    {
        var sent = request.Settings ?? new();
        var problems = new Problems();
        if (sent.HasHoursBetweenFeeds) problems.Unless(sent.HoursBetweenFeeds is >= 1 and <= 24, "hours_between_feeds", "Use 1 to 24 hours.");
        else problems.Unless(sent.FeedsPerDay is >= 1 and <= 24, "feeds_per_day", "Use 1 to 24 feeds.");
        problems.Unless(sent.AdjustmentPercent is >= -50 and <= 50, "adjustment_percent", "Use -50 to 50.");
        problems.Unless(sent.RoundToMl is 1 or 5 or 10, "round_to_ml", "Choose 1, 5 or 10 mL.");
        problems.ThrowIfAny();
        // What today's app has besides these stays.
        var settings = await saved.GetSettingsAsync();
        if (sent.HasAdjustExpressed) settings.ApplyAdjustmentToEBM = sent.AdjustExpressed;
        (settings.UseCustomFeedingSchedule, settings.FeedsPerDay, settings.HoursBetweenFeeds) = sent.HasHoursBetweenFeeds ? (true, null, (decimal)sent.HoursBetweenFeeds) : (true, (decimal?)sent.FeedsPerDay, (decimal?)null);
        (settings.AdjustmentPercentage, settings.RoundToNearest, settings.ShowSuggestedPillOnFeedSheet, settings.LastUpdated) = (sent.AdjustmentPercent, sent.RoundToMl, sent.Suggest, records.Now);
        await saved.SaveSettingsAsync(settings);
        return new() { Settings = ToContract(settings) };
    }

    private static int ForAFeed(decimal day, FormulaSettings s) => (int)decimal.Round(day / (decimal)s.FeedsPerDay / s.RoundToMl, MidpointRounding.AwayFromZero) * s.RoundToMl;

    /// <summary>Well outside what the WHO's standards have for the age, so 38 for 3.8 is caught, and a baby born early or big isn't.</summary>
    private static bool Fits(double kg, int months) => kg >= 1 + 0.3 * months && kg <= 6 + 1.2 * months;

    /// <summary>Whether a baby could have gone from one weight to the other: up 60 g a day at most, with half a kilo for the scales, and down a fifth.</summary>
    private static bool Follows(BaseMeasurement last, BaseMeasurement before)
    {
        var (now, was, days) = (MeasurementGrpcService.ToContract(last).WeightKg, MeasurementGrpcService.ToContract(before).WeightKg, (last.DateTime - before.DateTime).TotalDays);
        return now >= 0.8 * was && now <= was + 0.5 + 0.06 * days;
    }

    private static int Months(DateOnly from, DateOnly to) => Math.Max(0, (to.Year - from.Year) * 12 + to.Month - from.Month - (to.Day < from.Day ? 1 : 0));

    private static FormulaSettings ToContract(Feeding.Services.FormulaSettings s)
    {
        var settings = new FormulaSettings
        {
            FeedsPerDay = Math.Clamp(s.UseCustomFeedingSchedule ? (double)(s.FeedsPerDay ?? (s.HoursBetweenFeeds is > 0 and var hours ? 24 / hours : UsualFeeds)) : UsualFeeds, 1, 24),
            AdjustmentPercent = (int)Math.Clamp(s.AdjustmentPercentage, -50, 50), RoundToMl = s.RoundToNearest is 1 or 10 ? (int)s.RoundToNearest : 5, Suggest = s.ShowSuggestedPillOnFeedSheet, AdjustExpressed = s.ApplyAdjustmentToEBM,
        };
        if (s is { UseCustomFeedingSchedule: true, FeedsPerDay: null, HoursBetweenFeeds: >= 1 and <= 24 and var between }) settings.HoursBetweenFeeds = (double)between;
        return settings;
    }
}
