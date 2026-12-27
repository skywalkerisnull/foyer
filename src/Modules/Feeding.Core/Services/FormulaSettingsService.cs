using Microsoft.EntityFrameworkCore;
using Feeding.Data;
using Feeding.Models;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

/// <summary>
/// Service for managing formula feeding settings and preferences
/// </summary>
public class FormulaSettingsService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<FormulaSettingsService> _logger;

    public FormulaSettingsService(IDbContextFactory<FeedingContext> contextFactory, ILogger<FormulaSettingsService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Get current formula settings
    /// </summary>
    public async Task<FormulaSettings> GetSettingsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        
        var settingsJson = await context.AppSettings
            .Where(s => s.Key == "FormulaSettings")
            .Select(s => s.Value)
            .FirstOrDefaultAsync();

        if (string.IsNullOrEmpty(settingsJson))
        {
            return new FormulaSettings(); // Return default settings
        }

        try
        {
            return JsonSerializer.Deserialize<FormulaSettings>(settingsJson) ?? new FormulaSettings();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize formula settings, returning defaults");
            return new FormulaSettings();
        }
    }

    /// <summary>
    /// Save formula settings
    /// </summary>
    public async Task SaveSettingsAsync(FormulaSettings settings)
    {
        using var context = _contextFactory.CreateDbContext();
        
        var settingsJson = JsonSerializer.Serialize(settings);
        
        var existingSetting = await context.AppSettings
            .FirstOrDefaultAsync(s => s.Key == "FormulaSettings");

        if (existingSetting != null)
        {
            existingSetting.Value = settingsJson;
            existingSetting.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            context.AppSettings.Add(new AppSetting
            {
                Key = "FormulaSettings",
                Value = settingsJson,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Calculate target mL per feed based on current settings
    /// </summary>
    public async Task<FormulaCalculation> CalculateTargetAmountAsync()
    {
        var settings = await GetSettingsAsync();
        
        // Get the latest weight from BOTH growth and weight measurements (same logic as FormulaEstimationService)
        WeightMeasurementData? latestMeasurement = null;
        
        using (var context = _contextFactory.CreateDbContext())
        {
            var latestGrowth = await context.GrowthMeasurements
                .OrderByDescending(g => g.DateTime)
                .Select(g => new WeightMeasurementData 
                { 
                    Id = g.Id, 
                    DateTime = g.DateTime, 
                    NetWeightKilograms = g.NetWeightKilograms, 
                    Type = "Growth" 
                })
                .FirstOrDefaultAsync();
            
            var latestWeight = await context.WeightMeasurements
                .OrderByDescending(w => w.DateTime)
                .Select(w => new WeightMeasurementData 
                { 
                    Id = w.Id, 
                    DateTime = w.DateTime, 
                    NetWeightKilograms = w.NetWeightKilograms, 
                    Type = "Weight" 
                })
                .FirstOrDefaultAsync();
            
            // Find the most recent measurement across both tables
            var candidates = new[] { latestGrowth, latestWeight }
                .Where(m => m != null)
                .Cast<WeightMeasurementData>()
                .ToArray();
                
            latestMeasurement = candidates.Any() 
                ? candidates.OrderByDescending(m => m.DateTime).ThenByDescending(m => m.Id).First()
                : null;
        }

        if (latestMeasurement == null)
        {
            return new FormulaCalculation
            {
                HasValidData = false,
                Message = "No weight data available. Please add a weight or growth measurement."
            };
        }

        // Get birth date from OLDEST measurement across ALL measurement types
        // This gives us the most accurate estimate of birth/initial assessment time
        WeightMeasurementData? birthMeasurement = null;
        string birthSourceType = "";
        
        using (var context = _contextFactory.CreateDbContext())
        {
            var birthGrowth = await context.GrowthMeasurements
                .OrderBy(g => g.DateTime)
                .Select(g => new WeightMeasurementData 
                { 
                    Id = g.Id, 
                    DateTime = g.DateTime, 
                    NetWeightKilograms = g.NetWeightKilograms, 
                    Type = "Growth" 
                })
                .FirstOrDefaultAsync();
            
            var birthWeight = await context.WeightMeasurements
                .OrderBy(w => w.DateTime)
                .Select(w => new WeightMeasurementData 
                { 
                    Id = w.Id, 
                    DateTime = w.DateTime, 
                    NetWeightKilograms = w.NetWeightKilograms, 
                    Type = "Weight" 
                })
                .FirstOrDefaultAsync();
            
            var birthHeight = await context.HeightMeasurements
                .OrderBy(h => h.DateTime)
                .Select(h => new WeightMeasurementData 
                { 
                    Id = h.Id, 
                    DateTime = h.DateTime, 
                    NetWeightKilograms = 0, // Height doesn't have weight, but we use this for date
                    Type = "Height" 
                })
                .FirstOrDefaultAsync();
            
            // Find the earliest measurement across all tables
            var candidates = new[] { birthGrowth, birthWeight, birthHeight }
                .Where(m => m != null)
                .Cast<WeightMeasurementData>()
                .ToArray();
                
            if (candidates.Any())
            {
                birthMeasurement = candidates.OrderBy(m => m.DateTime).ThenBy(m => m.Id).First();
                birthSourceType = birthMeasurement.Type;
            }
        }

        if (birthMeasurement == null)
        {
            return new FormulaCalculation
            {
                HasValidData = false,
                Message = "No measurement data available. Please add a weight, height, or growth measurement."
            };
        }

        var ageInDays = (int)(DateTime.UtcNow - birthMeasurement.DateTime).TotalDays;
        
        // Log birth date source for debugging (to verify we're using the earliest measurement)
        _logger.LogInformation(
            "Baby age calculated as {AgeInDays} days (from {BirthSourceType} measurement at {BirthDateTime})", 
            ageInDays, birthSourceType, birthMeasurement.DateTime);
        
        // Get Queensland guidelines multiplier
        decimal qldMultiplier = ageInDays switch
        {
            <= 90 => 150m,   // 5 days to 3 months
            <= 180 => 120m,  // 3 to 6 months
            <= 365 => 100m,  // 6 to 12 months
            _ => 80m         // Over 12 months (reduced amount)
        };

        var qldDailyAmount = qldMultiplier * latestMeasurement.NetWeightKilograms;
        
        // Calculate based on user preferences
        decimal targetPerFeed;
        decimal totalDaily;

        if (settings.UseCustomFeedingSchedule && settings.FeedsPerDay.HasValue)
        {
            // Use custom feeds per day
            targetPerFeed = qldDailyAmount / settings.FeedsPerDay.Value;
            totalDaily = qldDailyAmount;
        }
        else if (settings.UseCustomFeedingSchedule && settings.HoursBetweenFeeds.HasValue)
        {
            // Use custom hours between feeds
            var feedsPerDay = 24m / settings.HoursBetweenFeeds.Value;
            targetPerFeed = qldDailyAmount / feedsPerDay;
            totalDaily = qldDailyAmount;
        }
        else
        {
            // Use Queensland guidelines default (7 feeds per day average)
            targetPerFeed = qldDailyAmount / 7m;
            totalDaily = qldDailyAmount;
        }

        // Apply user adjustments
        if (settings.AdjustmentPercentage != 0)
        {
            var adjustmentFactor = 1 + (settings.AdjustmentPercentage / 100m);
            targetPerFeed *= adjustmentFactor;
            totalDaily *= adjustmentFactor;
        }

        return new FormulaCalculation
        {
            HasValidData = true,
            TargetPerFeedMl = Math.Round(targetPerFeed, 0),
            TotalDailyMl = Math.Round(totalDaily, 0),
            BabyWeightKg = latestMeasurement.NetWeightKilograms,
            BabyAgeInDays = ageInDays,
            QldGuidelineMultiplier = qldMultiplier,
            QldRecommendedDaily = Math.Round(qldDailyAmount, 0),
            EffectiveFeedsPerDay = settings.GetEffectiveFeedsPerDay(),
            UsingCustomSchedule = settings.UseCustomFeedingSchedule,
            AdjustmentApplied = settings.AdjustmentPercentage
        };
    }
}

/// <summary>
/// Formula feeding settings model
/// </summary>
public class FormulaSettings
{
    /// <summary>
    /// Whether to use custom feeding schedule instead of Queensland guidelines default
    /// </summary>
    public bool UseCustomFeedingSchedule { get; set; } = false;

    /// <summary>
    /// Number of feeds per day (alternative to hours between feeds)
    /// </summary>
    public decimal? FeedsPerDay { get; set; }

    /// <summary>
    /// Hours between feeds (alternative to feeds per day)
    /// </summary>
    public decimal? HoursBetweenFeeds { get; set; }

    /// <summary>
    /// Percentage adjustment to Queensland guidelines (-50% to +50%)
    /// </summary>
    public decimal AdjustmentPercentage { get; set; } = 0;

    /// <summary>
    /// Whether to apply adjustment to EBM amounts as well
    /// </summary>
    public bool ApplyAdjustmentToEBM { get; set; } = true;

    /// <summary>
    /// Notes about the feeding schedule
    /// </summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Use the older 140 mL/kg @ 6 mo+ guideline instead of the modern
    /// QLD Health schedule (135 / 120 / etc).
    /// </summary>
    public bool UseOlderGuidelines { get; set; } = false;

    /// <summary>
    /// Round per-feed suggestions to the nearest N mL (1, 5, or 10).
    /// </summary>
    public decimal RoundToNearest { get; set; } = 5m;

    /// <summary>
    /// Whether the FeedSheet should surface a "Suggested volume" pill from the
    /// formula calculator. FeedSheet is owned by another worker — this flag is
    /// the source of truth that wires the two screens together.
    /// </summary>
    public bool ShowSuggestedPillOnFeedSheet { get; set; } = true;

    /// <summary>
    /// When settings were last updated
    /// </summary>
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Get effective feeds per day based on current settings
    /// </summary>
    public decimal GetEffectiveFeedsPerDay()
    {
        if (FeedsPerDay.HasValue)
            return FeedsPerDay.Value;
        
        if (HoursBetweenFeeds.HasValue)
            return 24m / HoursBetweenFeeds.Value;
        
        return 7m; // Default Queensland guidelines
    }

    /// <summary>
    /// Get effective hours between feeds
    /// </summary>
    public decimal GetEffectiveHoursBetweenFeeds()
    {
        return 24m / GetEffectiveFeedsPerDay();
    }
}

/// <summary>
/// Result of formula calculation
/// </summary>
public class FormulaCalculation
{
    public bool HasValidData { get; set; }
    public string? Message { get; set; }
    
    public decimal TargetPerFeedMl { get; set; }
    public decimal TotalDailyMl { get; set; }
    public decimal BabyWeightKg { get; set; }
    public int BabyAgeInDays { get; set; }
    
    public decimal QldGuidelineMultiplier { get; set; }
    public decimal QldRecommendedDaily { get; set; }
    
    public decimal EffectiveFeedsPerDay { get; set; }
    public bool UsingCustomSchedule { get; set; }
    public decimal AdjustmentApplied { get; set; }

    public string AgeDisplay => BabyAgeInDays switch
    {
        < 7 => $"{BabyAgeInDays} days",
        < 30 => $"{BabyAgeInDays / 7} weeks, {BabyAgeInDays % 7} days",
        < 365 => $"{BabyAgeInDays / 30} months, {(BabyAgeInDays % 30) / 7} weeks",
        _ => $"{BabyAgeInDays / 365} years, {(BabyAgeInDays % 365) / 30} months"
    };

    public string ScheduleDisplay => UsingCustomSchedule 
        ? $"{EffectiveFeedsPerDay:F1} feeds/day" 
        : "Queensland guidelines (7 feeds/day avg)";
}