using Microsoft.EntityFrameworkCore;
using Feeding.Data;
using Feeding.Models.Measurements;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

/// <summary>
/// Service for calculating estimated formula requirements based on Queensland Government guidelines
/// Uses earliest weight measurement (Growth or Weight) as date of birth
/// Uses latest weight measurement (Growth or Weight) for current weight
/// </summary>
public class FormulaEstimationService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<FormulaEstimationService> _logger;

    public FormulaEstimationService(IDbContextFactory<FeedingContext> contextFactory, ILogger<FormulaEstimationService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Calculate estimated formula amount based on Queensland Government guidelines
    /// 5 days to 3 months: 150 mL × baby's weight in kg
    /// 3 to 6 months: 120 mL × baby's weight in kg  
    /// 6 to 12 months: 100 mL × baby's weight in kg
    /// </summary>
    public async Task<FormulaEstimation> GetFormulaEstimationAsync()
    {
        // Execute queries sequentially to avoid DbContext threading issues
        // Still efficient as each query uses indexes and returns 1 record max
        
        WeightMeasurementData? growthFirst = null;
        WeightMeasurementData? growthLast = null;
        WeightMeasurementData? weightFirst = null;
        WeightMeasurementData? weightLast = null;
        
        using (var context = _contextFactory.CreateDbContext())
        {
            growthFirst = await context.GrowthMeasurements
                .OrderBy(g => g.DateTime)
                .Select(g => new WeightMeasurementData 
                { 
                    Id = g.Id, 
                    DateTime = g.DateTime, 
                    NetWeightKilograms = g.NetWeightKilograms, 
                    Type = "Growth" 
                })
                .FirstOrDefaultAsync();
        }
        
        using (var context = _contextFactory.CreateDbContext())
        {
            growthLast = await context.GrowthMeasurements
                .OrderByDescending(g => g.DateTime)
                .Select(g => new WeightMeasurementData 
                { 
                    Id = g.Id, 
                    DateTime = g.DateTime, 
                    NetWeightKilograms = g.NetWeightKilograms, 
                    Type = "Growth" 
                })
                .FirstOrDefaultAsync();
        }
        
        using (var context = _contextFactory.CreateDbContext())
        {
            weightFirst = await context.WeightMeasurements
                .OrderBy(w => w.DateTime)
                .Select(w => new WeightMeasurementData 
                { 
                    Id = w.Id, 
                    DateTime = w.DateTime, 
                    NetWeightKilograms = w.NetWeightKilograms, 
                    Type = "Weight" 
                })
                .FirstOrDefaultAsync();
        }
        
        using (var context = _contextFactory.CreateDbContext())
        {
            weightLast = await context.WeightMeasurements
                .OrderByDescending(w => w.DateTime)
                .Select(w => new WeightMeasurementData 
                { 
                    Id = w.Id, 
                    DateTime = w.DateTime, 
                    NetWeightKilograms = w.NetWeightKilograms, 
                    Type = "Weight" 
                })
                .FirstOrDefaultAsync();
        }
        
        // Collect all non-null results
        var candidates = new List<WeightMeasurementData>();
        
        if (growthFirst != null) candidates.Add(growthFirst);
        if (growthLast != null) candidates.Add(growthLast);
        if (weightFirst != null) candidates.Add(weightFirst);
        if (weightLast != null) candidates.Add(weightLast);
        
        // Remove duplicates (same record appears as both first and last in single-record tables)
        var uniqueCandidates = candidates
            .GroupBy(c => new { c.Type, c.Id })
            .Select(g => g.First())
            .ToList();
        
        if (!uniqueCandidates.Any())
        {
            return new FormulaEstimation
            {
                HasSufficientData = false,
                Message = "Need at least one weight or growth measurement to calculate formula requirements"
            };
        }

        // Manual comparison on application side - handles all edge cases
        var birthMeasurement = uniqueCandidates.OrderBy(m => m.DateTime).ThenBy(m => m.Id).First();
        var latestMeasurement = uniqueCandidates.OrderByDescending(m => m.DateTime).ThenByDescending(m => m.Id).First();
        
        _logger.LogInformation("Executed 4 sequential queries, found {CandidateCount} candidates, {UniqueCount} unique", 
            candidates.Count, uniqueCandidates.Count);
        _logger.LogInformation("Birth measurement: {BirthType}:{BirthId} Date:{BirthDate:yyyy-MM-dd HH:mm} Weight:{BirthWeight:F3}kg", 
            birthMeasurement.Type, birthMeasurement.Id, birthMeasurement.DateTime, birthMeasurement.NetWeightKilograms);
        _logger.LogInformation("Latest measurement: {LatestType}:{LatestId} Date:{LatestDate:yyyy-MM-dd HH:mm} Weight:{LatestWeight:F3}kg", 
            latestMeasurement.Type, latestMeasurement.Id, latestMeasurement.DateTime, latestMeasurement.NetWeightKilograms);

        _logger.LogInformation("Birth measurement: {BirthType}:{BirthId} Date:{BirthDate:yyyy-MM-dd HH:mm} Weight:{BirthWeight:F3}kg", 
            birthMeasurement.Type, birthMeasurement.Id, birthMeasurement.DateTime, birthMeasurement.NetWeightKilograms);
        _logger.LogInformation("Latest measurement: {LatestType}:{LatestId} Date:{LatestDate:yyyy-MM-dd HH:mm} Weight:{LatestWeight:F3}kg", 
            latestMeasurement.Type, latestMeasurement.Id, latestMeasurement.DateTime, latestMeasurement.NetWeightKilograms);

        var dateOfBirth = birthMeasurement.DateTime;
        var currentAge = DateTime.UtcNow - dateOfBirth;
        var ageInDays = (int)currentAge.TotalDays;
        var currentWeightKg = latestMeasurement.NetWeightKilograms;

        _logger.LogInformation("Calculated age: {AgeInDays} days from birth date {BirthDate:yyyy-MM-dd} to now {Now:yyyy-MM-dd}", 
            ageInDays, dateOfBirth, DateTime.UtcNow);
        _logger.LogInformation("Using weight: {Weight:F3}kg for formula calculation", currentWeightKg);

        return CalculateFormulaRequirement(ageInDays, currentWeightKg, dateOfBirth, latestMeasurement.DateTime);
    }

    /// <summary>
    /// Calculate formula estimation for a specific weight and age
    /// </summary>
    public FormulaEstimation CalculateFormulaRequirement(int ageInDays, decimal weightKg, DateTime dateOfBirth, DateTime measurementDate)
    {
        var estimation = new FormulaEstimation
        {
            HasSufficientData = true,
            BabyAgeInDays = ageInDays,
            CurrentWeightKg = weightKg,
            DateOfBirth = dateOfBirth,
            LatestMeasurementDate = measurementDate
        };

        // Queensland Government formula guidelines
        if (ageInDays < 5)
        {
            // Too young for formula estimation (colostrum period)
            estimation.HasSufficientData = false;
            estimation.Message = "Baby too young for formula estimation (under 5 days)";
            return estimation;
        }
        else if (ageInDays <= 90) // 5 days to 3 months
        {
            estimation.FormulaMultiplier = 150m;
            estimation.AgeCategory = "5 days to 3 months";
        }
        else if (ageInDays <= 180) // 3 to 6 months
        {
            estimation.FormulaMultiplier = 120m;
            estimation.AgeCategory = "3 to 6 months";
        }
        else if (ageInDays <= 365) // 6 to 12 months
        {
            estimation.FormulaMultiplier = 100m;
            estimation.AgeCategory = "6 to 12 months";
        }
        else
        {
            // Over 12 months - formula requirements change significantly
            estimation.HasSufficientData = false;
            estimation.Message = "Over 12 months - consult pediatrician for feeding requirements";
            return estimation;
        }

        // Calculate daily requirement
        estimation.DailyRequirementMl = estimation.FormulaMultiplier * weightKg;
        
        // Estimate per-feed amount (assuming 6-8 feeds per day)
        estimation.EstimatedPerFeedMl = estimation.DailyRequirementMl / 7m; // Average of 6-8 feeds
        estimation.PerFeedRangeLowMl = estimation.DailyRequirementMl / 8m;
        estimation.PerFeedRangeHighMl = estimation.DailyRequirementMl / 6m;

        return estimation;
    }



    /// <summary>
    /// Get estimated formula amount for current feeding
    /// </summary>
    public async Task<decimal?> GetSuggestedFormulaAmountAsync()
    {
        var estimation = await GetFormulaEstimationAsync();
        return estimation.HasSufficientData ? estimation.EstimatedPerFeedMl : null;
    }

    /// <summary>
    /// Get estimated EBM amount (loosely applied formula calculation)
    /// EBM typically has similar volume requirements but may be slightly less due to higher caloric density
    /// </summary>
    public async Task<decimal?> GetSuggestedEBMAmountAsync()
    {
        var estimation = await GetFormulaEstimationAsync();
        if (!estimation.HasSufficientData) return null;
        
        // EBM typically requires 10-15% less volume than formula due to higher caloric density
        return estimation.EstimatedPerFeedMl * 0.9m; // 10% reduction
    }
}

/// <summary>
/// Formula estimation result based on Queensland Government guidelines
/// </summary>
public class FormulaEstimation
{
    public bool HasSufficientData { get; set; }
    public string? Message { get; set; }
    public int BabyAgeInDays { get; set; }
    public decimal CurrentWeightKg { get; set; }
    public DateTime DateOfBirth { get; set; }
    public DateTime LatestMeasurementDate { get; set; }
    
    public string AgeCategory { get; set; } = "";
    public decimal FormulaMultiplier { get; set; }
    public decimal DailyRequirementMl { get; set; }
    public decimal EstimatedPerFeedMl { get; set; }
    public decimal PerFeedRangeLowMl { get; set; }
    public decimal PerFeedRangeHighMl { get; set; }
    
    // Display properties
    public string AgeDisplay => BabyAgeInDays switch
    {
        < 7 => $"{BabyAgeInDays} days",
        < 30 => $"{BabyAgeInDays / 7} weeks, {BabyAgeInDays % 7} days",
        < 365 => $"{BabyAgeInDays / 30} months, {(BabyAgeInDays % 30) / 7} weeks",
        _ => $"{BabyAgeInDays / 365} years, {(BabyAgeInDays % 365) / 30} months"
    };
    
    public string FormulaRequirementDisplay => HasSufficientData 
        ? $"{DailyRequirementMl:F0} mL/day ({EstimatedPerFeedMl:F0} mL per feed)"
        : Message ?? "Insufficient data";
        
    public string PerFeedRangeDisplay => HasSufficientData
        ? $"{PerFeedRangeLowMl:F0}-{PerFeedRangeHighMl:F0} mL"
        : "N/A";
        
    public string GuidelineDisplay => HasSufficientData
        ? $"{FormulaMultiplier:F0} mL × {CurrentWeightKg:F2} kg = {DailyRequirementMl:F0} mL/day"
        : "N/A";
}

/// <summary>
/// Data transfer object for combining weight measurements from different tables
/// </summary>
public class WeightMeasurementData
{
    public int Id { get; set; }
    public DateTime DateTime { get; set; }
    public decimal NetWeightKilograms { get; set; }
    public string Type { get; set; } = "";
}