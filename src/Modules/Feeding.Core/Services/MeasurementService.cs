using Microsoft.EntityFrameworkCore;
using Feeding.Data;
using Feeding.Models.Measurements;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public class MeasurementService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTimeService;
    private readonly ILogger<MeasurementService> _logger;

    private readonly SubmissionDedupService? _dedup;

    public MeasurementService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTimeService,
        ILogger<MeasurementService> logger,
        SubmissionDedupService? dedup = null)
    {
        _contextFactory = contextFactory;
        _realTimeService = realTimeService;
        _logger = logger;
        _dedup = dedup;
    }

    /// <summary>
    /// Helper: route a create-row call through the SubmissionDedupService when
    /// available so retries with the same key collapse onto the same row.
    /// Falls back to the raw delegate when no dedup service was injected
    /// (legacy callers, tests).
    /// </summary>
    private Task<T> WithNonceAsync<T>(string op, Guid? key, Func<Task<T>> create) where T : class =>
        _dedup is null ? create() : _dedup.RunIdempotentAsync(op, key, create);

    /// <summary>
    /// Gets a properly encoded degree symbol for display
    /// </summary>
    public static string DegreeCelsius => "°C";

    /// <summary>
    /// Format temperature for display with proper degree symbol
    /// </summary>
    public static string FormatTemperature(decimal temperature)
    {
        return $"{temperature:F1}°C";
    }

    #region Temperature Measurements

    /// <summary>
    /// Create a new temperature measurement
    /// </summary>
    public Task<TemperatureMeasurement> CreateTemperatureMeasurementAsync(
        TemperatureMeasurement measurement,
        Guid? submissionKey = null) =>
        WithNonceAsync("temp", submissionKey, async () =>
        {
            using var context = _contextFactory.CreateDbContext();
            // Ensure UTC
            measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ?
                measurement.DateTime : measurement.DateTime.ToUniversalTime();
            measurement.CreatedAt = DateTime.UtcNow;

            context.TemperatureMeasurements.Add(measurement);
            await context.SaveChangesAsync();

            await _realTimeService.NotifyMeasurementAddedAsync(measurement.Id, "Temperature", "Current User");
            return measurement;
        });

    /// <summary>
    /// Get all temperature measurements
    /// </summary>
    public async Task<List<TemperatureMeasurement>> GetTemperatureMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.TemperatureMeasurements
            .Include(t => t.FeedingEntry)
            .OrderByDescending(t => t.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get temperature measurements for a specific time period
    /// </summary>
    public async Task<List<TemperatureMeasurement>> GetTemperatureMeasurementsAsync(DateTime fromUtc, DateTime toUtc)
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.TemperatureMeasurements
            .Include(t => t.FeedingEntry)
            .Where(t => t.DateTime >= fromUtc && t.DateTime <= toUtc)
            .OrderByDescending(t => t.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get the latest temperature measurement
    /// </summary>
    public async Task<TemperatureMeasurement?> GetLatestTemperatureMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.TemperatureMeasurements
            .Include(t => t.FeedingEntry)
            .OrderByDescending(t => t.DateTime)
            .FirstOrDefaultAsync();
    }

    #endregion

    #region Weight Measurements

    /// <summary>
    /// Create a new weight measurement
    /// </summary>
    public Task<WeightMeasurement> CreateWeightMeasurementAsync(
        WeightMeasurement measurement,
        Guid? submissionKey = null) =>
        WithNonceAsync("weight", submissionKey, async () =>
        {
            using var context = _contextFactory.CreateDbContext();
            measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ?
                measurement.DateTime : measurement.DateTime.ToUniversalTime();
            measurement.CreatedAt = DateTime.UtcNow;

            context.WeightMeasurements.Add(measurement);
            await context.SaveChangesAsync();
            await _realTimeService.NotifyMeasurementAddedAsync(measurement.Id, "Weight", "Current User");
            return measurement;
        });

    /// <summary>
    /// Get all weight measurements
    /// </summary>
    public async Task<List<WeightMeasurement>> GetWeightMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.WeightMeasurements
            .Include(w => w.FeedingEntry)
            .OrderByDescending(w => w.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get the latest weight measurement
    /// </summary>
    public async Task<WeightMeasurement?> GetLatestWeightMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.WeightMeasurements
            .OrderByDescending(w => w.DateTime)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Get the earliest weight measurement — used by ProfileScreen to seed
    /// "birth weight" when the user has been logging from day one and never
    /// explicitly entered a birth weight on the profile.
    /// </summary>
    public async Task<WeightMeasurement?> GetEarliestWeightMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.WeightMeasurements
            .OrderBy(w => w.DateTime)
            .FirstOrDefaultAsync();
    }

    #endregion

    #region Height Measurements

    /// <summary>
    /// Create a new height measurement
    /// </summary>
    public Task<HeightMeasurement> CreateHeightMeasurementAsync(
        HeightMeasurement measurement,
        Guid? submissionKey = null) =>
        WithNonceAsync("height", submissionKey, async () =>
        {
            using var context = _contextFactory.CreateDbContext();
            measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ?
                measurement.DateTime : measurement.DateTime.ToUniversalTime();
            measurement.CreatedAt = DateTime.UtcNow;

            context.HeightMeasurements.Add(measurement);
            await context.SaveChangesAsync();
            await _realTimeService.NotifyMeasurementAddedAsync(measurement.Id, "Height", "Current User");
            return measurement;
        });

    /// <summary>
    /// Get all height measurements
    /// </summary>
    public async Task<List<HeightMeasurement>> GetHeightMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.HeightMeasurements
            .Include(h => h.FeedingEntry)
            .OrderByDescending(h => h.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get the latest height measurement
    /// </summary>
    public async Task<HeightMeasurement?> GetLatestHeightMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.HeightMeasurements
            .OrderByDescending(h => h.DateTime)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Get the earliest height measurement — used by ProfileScreen to seed
    /// "birth height" when the user has been logging from day one and never
    /// explicitly entered a birth height on the profile.
    /// </summary>
    public async Task<HeightMeasurement?> GetEarliestHeightMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.HeightMeasurements
            .OrderBy(h => h.DateTime)
            .FirstOrDefaultAsync();
    }

    #endregion

    #region Head Circumference Measurements

    /// <summary>
    /// Create a new head circumference measurement
    /// </summary>
    public Task<HeadCircumferenceMeasurement> CreateHeadCircumferenceMeasurementAsync(
        HeadCircumferenceMeasurement measurement,
        Guid? submissionKey = null) =>
        WithNonceAsync("head", submissionKey, async () =>
        {
            using var context = _contextFactory.CreateDbContext();
            measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ?
                measurement.DateTime : measurement.DateTime.ToUniversalTime();
            measurement.CreatedAt = DateTime.UtcNow;

            context.HeadCircumferenceMeasurements.Add(measurement);
            await context.SaveChangesAsync();
            await _realTimeService.NotifyMeasurementAddedAsync(measurement.Id, "HeadCircumference", "Current User");
            return measurement;
        });

    /// <summary>
    /// Get all head circumference measurements (newest first, mirrors GetHeightMeasurementsAsync).
    /// </summary>
    public async Task<List<HeadCircumferenceMeasurement>> GetHeadCircumferenceMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.HeadCircumferenceMeasurements
            .Include(h => h.FeedingEntry)
            .OrderByDescending(h => h.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get the latest head circumference measurement.
    /// </summary>
    public async Task<HeadCircumferenceMeasurement?> GetLatestHeadCircumferenceMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.HeadCircumferenceMeasurements
            .OrderByDescending(h => h.DateTime)
            .FirstOrDefaultAsync();
    }

    #endregion

    #region Every weight, length and head, those taken together too

    /// <summary>Newest first. A weight taken with a length is one row of its own kind, so <see cref="GetWeightMeasurementsAsync"/> leaves it out. To read, not to change.</summary>
    public async Task<List<WeightMeasurement>> GetEveryWeightAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        var alone = await context.WeightMeasurements.AsNoTracking().ToListAsync();
        var together = await context.GrowthMeasurements.AsNoTracking().ToListAsync();
        return [.. alone.Concat(together.Select(g => new WeightMeasurement
        {
            Id = g.Id, DateTime = g.DateTime, Notes = g.Notes, WeightGrams = g.WeightGrams, IsClothed = g.IsClothed, ClothingWeightGrams = g.ClothingWeightGrams, ScaleType = g.ScaleType,
        })).OrderByDescending(w => w.DateTime)];
    }

    /// <inheritdoc cref="GetEveryWeightAsync"/>
    public async Task<List<HeightMeasurement>> GetEveryHeightAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        var alone = await context.HeightMeasurements.AsNoTracking().ToListAsync();
        var together = await context.GrowthMeasurements.AsNoTracking().ToListAsync();
        return [.. alone.Concat(together.Select(g => new HeightMeasurement
        {
            Id = g.Id, DateTime = g.DateTime, Notes = g.Notes, HeightCentimetres = g.HeightCentimetres, IsMeasuredLyingDown = g.IsMeasuredLyingDown, Method = g.HeightMethod,
        })).OrderByDescending(h => h.DateTime)];
    }

    /// <inheritdoc cref="GetEveryWeightAsync"/>
    public async Task<List<HeadCircumferenceMeasurement>> GetEveryHeadAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        var alone = await context.HeadCircumferenceMeasurements.AsNoTracking().ToListAsync();
        var together = await context.GrowthMeasurements.AsNoTracking().Where(g => g.HeadCircumferenceCm != null).ToListAsync();
        return [.. alone.Concat(together.Select(g => new HeadCircumferenceMeasurement { Id = g.Id, DateTime = g.DateTime, Notes = g.Notes, HeadCircumferenceCm = g.HeadCircumferenceCm!.Value })).OrderByDescending(h => h.DateTime)];
    }

    #endregion

    #region Growth Measurements (Combined Weight & Height)

    /// <summary>
    /// Create a new growth measurement (combined weight and height)
    /// </summary>
    public Task<GrowthMeasurement> CreateGrowthMeasurementAsync(
        GrowthMeasurement measurement,
        Guid? submissionKey = null) =>
        WithNonceAsync("growth", submissionKey, async () =>
        {
            using var context = _contextFactory.CreateDbContext();
            measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ?
                measurement.DateTime : measurement.DateTime.ToUniversalTime();
            measurement.CreatedAt = DateTime.UtcNow;

            context.GrowthMeasurements.Add(measurement);
            await context.SaveChangesAsync();
            await _realTimeService.NotifyMeasurementAddedAsync(measurement.Id, "Growth", "Current User");
            return measurement;
        });

    /// <summary>
    /// Get all growth measurements
    /// </summary>
    public async Task<List<GrowthMeasurement>> GetGrowthMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.GrowthMeasurements
            .Include(g => g.FeedingEntry)
            .OrderByDescending(g => g.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get the latest growth measurement
    /// </summary>
    public async Task<GrowthMeasurement?> GetLatestGrowthMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.GrowthMeasurements
            .OrderByDescending(g => g.DateTime)
            .FirstOrDefaultAsync();
    }

    #endregion

    #region Sleep Measurements

    /// <summary>
    /// Create a new sleep measurement
    /// </summary>
    public async Task<SleepMeasurement> CreateSleepMeasurementAsync(SleepMeasurement measurement)
    {
        using var context = _contextFactory.CreateDbContext();
        
        measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ? 
            measurement.DateTime : measurement.DateTime.ToUniversalTime();
        measurement.CreatedAt = DateTime.UtcNow;
        
        context.SleepMeasurements.Add(measurement);
        await context.SaveChangesAsync();
        
        // Notify about the new measurement via server push (instant)
        await _realTimeService.NotifyMeasurementAddedAsync(measurement.Id, "Sleep", "Current User");
        
        return measurement;
    }

    /// <summary>
    /// Get all sleep measurements
    /// </summary>
    public async Task<List<SleepMeasurement>> GetSleepMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.SleepMeasurements
            .Include(s => s.FeedingEntry)
            .OrderByDescending(s => s.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get the latest sleep measurement
    /// </summary>
    public async Task<SleepMeasurement?> GetLatestSleepMeasurementAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.SleepMeasurements
            .OrderByDescending(s => s.DateTime)
            .FirstOrDefaultAsync();
    }

    #endregion

    #region General Measurements

    /// <summary>
    /// Get all measurements of any type
    /// </summary>
    public async Task<List<BaseMeasurement>> GetAllMeasurementsAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Measurements
            .Include(m => m.FeedingEntry)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get measurements by type
    /// </summary>
    public async Task<List<T>> GetMeasurementsByTypeAsync<T>() where T : BaseMeasurement
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Set<T>()
            .Include(m => m.FeedingEntry)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Get measurements for a specific feeding entry
    /// </summary>
    public async Task<List<BaseMeasurement>> GetMeasurementsForFeedingAsync(int feedingEntryId)
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Measurements
            .Where(m => m.FeedingEntryId == feedingEntryId)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Returns the DateTime of the earliest weight or growth measurement,
    /// used as a proxy for the baby's date of birth.
    /// </summary>
    public async Task<DateTime?> GetEstimatedDateOfBirthAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Measurements
            .Where(m => m.MeasurementType == "Weight" || m.MeasurementType == "Growth")
            .OrderBy(m => m.DateTime)
            .Select(m => (DateTime?)m.DateTime)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Get body (weight/height/growth) measurements within a UTC date range
    /// </summary>
    public async Task<List<BaseMeasurement>> GetBodyMeasurementsInRangeAsync(DateTime fromUtc, DateTime toUtc, bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.Measurements.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.Measurements.AsQueryable();
        return await query
            .Where(m => (m.MeasurementType == "Weight" || m.MeasurementType == "Height" || m.MeasurementType == "Growth")
                        && m.DateTime >= fromUtc && m.DateTime <= toUtc)
            .OrderByDescending(m => m.DateTime)
            .ToListAsync();
    }

    /// <summary>
    /// Delete a measurement (soft delete)
    /// </summary>
    public async Task SoftDeleteMeasurementAsync(int measurementId)
    {
        using var context = _contextFactory.CreateDbContext();
        var measurement = await context.Measurements.FindAsync(measurementId);
        if (measurement != null)
        {
            measurement.IsDeleted = true;
            measurement.DeletedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
            await _realTimeService.NotifyDataChanged();
        }
    }

    /// <summary>
    /// Restore a soft-deleted measurement
    /// </summary>
    public async Task RestoreMeasurementAsync(int measurementId)
    {
        using var context = _contextFactory.CreateDbContext();
        var measurement = await context.Measurements.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(m => m.Id == measurementId);
        if (measurement != null)
        {
            measurement.IsDeleted = false;
            measurement.DeletedAt = null;
            await context.SaveChangesAsync();
            await _realTimeService.NotifyDataChanged();
        }
    }

    /// <summary>
    /// Update a measurement
    /// </summary>
    public async Task<T> UpdateMeasurementAsync<T>(T measurement) where T : BaseMeasurement
    {
        using var context = _contextFactory.CreateDbContext();

        measurement.UpdatedAt = DateTime.UtcNow;

        // Ensure UTC
        measurement.DateTime = measurement.DateTime.Kind == DateTimeKind.Utc ?
            measurement.DateTime : measurement.DateTime.ToUniversalTime();

        context.Set<T>().Update(measurement);
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
        return measurement;
    }

    /// <summary>
    /// Promote a Weight or Height measurement to a Growth measurement (combined).
    /// Soft-deletes the original and creates a new Growth record.
    /// </summary>
    public async Task<GrowthMeasurement> PromoteToGrowthAsync(int originalId, GrowthMeasurement growth)
    {
        using var context = _contextFactory.CreateDbContext();
        var original = await context.Measurements.FindAsync(originalId);
        if (original != null)
        {
            original.IsDeleted = true;
            original.DeletedAt = DateTime.UtcNow;
        }
        growth.DateTime = growth.DateTime.Kind == DateTimeKind.Utc ? growth.DateTime : growth.DateTime.ToUniversalTime();
        growth.CreatedAt = DateTime.UtcNow;
        context.GrowthMeasurements.Add(growth);
        await context.SaveChangesAsync();
        await _realTimeService.NotifyMeasurementAddedAsync(growth.Id, "Growth", "Current User");
        return growth;
    }

    #endregion

    #region Statistics and Analytics

    /// <summary>
    /// Get temperature statistics for the last 24 hours
    /// </summary>
    public async Task<TemperatureStats> GetTemperatureStatsAsync(int hoursBack = 24)
    {
        using var context = _contextFactory.CreateDbContext();
        var fromTime = DateTime.UtcNow.AddHours(-hoursBack);
        
        var temperatures = await context.TemperatureMeasurements
            .Where(t => t.DateTime >= fromTime)
            .Select(t => t.TemperatureCelsius)
            .ToListAsync();

        if (!temperatures.Any())
        {
            return new TemperatureStats();
        }

        return new TemperatureStats
        {
            Count = temperatures.Count,
            MinTemperature = temperatures.Min(),
            MaxTemperature = temperatures.Max(),
            AverageTemperature = temperatures.Average(),
            LatestTemperature = await GetLatestTemperatureMeasurementAsync()
        };
    }

    /// <summary>
    /// Get weight statistics (Australian medical standards)
    /// </summary>
    public async Task<WeightStats> GetWeightStatsAsync(int daysBack = 30)
    {
        using var context = _contextFactory.CreateDbContext();
        var fromTime = DateTime.UtcNow.AddDays(-daysBack);
        
        var weights = await context.WeightMeasurements
            .Where(w => w.DateTime >= fromTime)
            .OrderBy(w => w.DateTime)
            .ToListAsync();

        var latest = weights.LastOrDefault();
        var previous = weights.Count > 1 ? weights[^2] : null;

        return new WeightStats
        {
            Count = weights.Count,
            LatestWeight = latest,
            PreviousWeight = previous,
            WeightChangeGrams = latest != null && previous != null 
                ? latest.NetWeightGrams - previous.NetWeightGrams 
                : null,
            HasData = weights.Any()
        };
    }

    /// <summary>
    /// Get height statistics (Australian medical standards)
    /// </summary>
    public async Task<HeightStats> GetHeightStatsAsync(int daysBack = 30)
    {
        using var context = _contextFactory.CreateDbContext();
        var fromTime = DateTime.UtcNow.AddDays(-daysBack);
        
        var heights = await context.HeightMeasurements
            .Where(h => h.DateTime >= fromTime)
            .OrderBy(h => h.DateTime)
            .ToListAsync();

        var latest = heights.LastOrDefault();
        var previous = heights.Count > 1 ? heights[^2] : null;

        return new HeightStats
        {
            Count = heights.Count,
            LatestHeight = latest,
            PreviousHeight = previous,
            HeightChangeCm = latest != null && previous != null 
                ? latest.HeightCentimetres - previous.HeightCentimetres 
                : null,
            HasData = heights.Any()
        };
    }

    /// <summary>
    /// Get growth statistics (combined weight and height)
    /// </summary>
    public async Task<GrowthStats> GetGrowthStatsAsync(int daysBack = 30)
    {
        using var context = _contextFactory.CreateDbContext();
        var fromTime = DateTime.UtcNow.AddDays(-daysBack);
        
        var growthMeasurements = await context.GrowthMeasurements
            .Where(g => g.DateTime >= fromTime)
            .OrderBy(g => g.DateTime)
            .ToListAsync();

        var latest = growthMeasurements.LastOrDefault();

        return new GrowthStats
        {
            Count = growthMeasurements.Count,
            LatestGrowth = latest,
            HasData = growthMeasurements.Any()
        };
    }

    /// <summary>
    /// Get measurement counts by type
    /// </summary>
    public async Task<Dictionary<string, int>> GetMeasurementCountsByTypeAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.Measurements
            .GroupBy(m => m.MeasurementType)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Type, x => x.Count);
    }

    #endregion
}

/// <summary>
/// Temperature statistics model
/// </summary>
public class TemperatureStats
{
    public int Count { get; set; }
    public decimal MinTemperature { get; set; }
    public decimal MaxTemperature { get; set; }
    public decimal AverageTemperature { get; set; }
    public TemperatureMeasurement? LatestTemperature { get; set; }
    
    public bool HasData => Count > 0;
    
    public string MinTemperatureDisplay => HasData ? $"{MinTemperature:F1}°C" : "N/A";
    public string MaxTemperatureDisplay => HasData ? $"{MaxTemperature:F1}°C" : "N/A";
    public string AverageTemperatureDisplay => HasData ? $"{AverageTemperature:F1}°C" : "N/A";
}

/// <summary>
/// Weight statistics model (Australian medical standards)
/// </summary>
public class WeightStats
{
    public int Count { get; set; }
    public WeightMeasurement? LatestWeight { get; set; }
    public WeightMeasurement? PreviousWeight { get; set; }
    public decimal? WeightChangeGrams { get; set; }
    public bool HasData { get; set; }
    
    public string LatestWeightDisplay => LatestWeight != null ? $"{LatestWeight.NetWeightKilograms:F3}kg" : "N/A";
    public string WeightChangeDisplay => WeightChangeGrams.HasValue 
        ? $"{(WeightChangeGrams >= 0 ? "+" : "")}{WeightChangeGrams.Value / 1000m:F3}kg" 
        : "First measurement";
}

/// <summary>
/// Height statistics model (Australian medical standards)
/// </summary>
public class HeightStats
{
    public int Count { get; set; }
    public HeightMeasurement? LatestHeight { get; set; }
    public HeightMeasurement? PreviousHeight { get; set; }
    public decimal? HeightChangeCm { get; set; }
    public bool HasData { get; set; }
    
    public string LatestHeightDisplay => LatestHeight != null ? $"{LatestHeight.HeightCentimetres:F1}cm" : "N/A";
    public string HeightChangeDisplay => HeightChangeCm.HasValue 
        ? $"{(HeightChangeCm >= 0 ? "+" : "")}{HeightChangeCm.Value:F1}cm" 
        : "First measurement";
}

/// <summary>
/// Growth statistics model (combined weight and height)
/// </summary>
public class GrowthStats
{
    public int Count { get; set; }
    public GrowthMeasurement? LatestGrowth { get; set; }
    public bool HasData { get; set; }
    
    public string LatestGrowthDisplay => LatestGrowth != null 
        ? $"{LatestGrowth.NetWeightKilograms:F3}kg, {LatestGrowth.HeightCentimetres:F1}cm" 
        : "N/A";
        
    public string BMIDisplay => LatestGrowth != null 
        ? $"{LatestGrowth.BMI:F1}" 
        : "N/A";
}