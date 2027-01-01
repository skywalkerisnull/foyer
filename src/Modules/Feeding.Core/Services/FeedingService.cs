using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Measurements;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public class FeedingService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTimeService;
    private readonly ILogger<FeedingService> _logger;
    private readonly SleepSessionService _sleepSessionService;
    private readonly SleepStateSingleton _sleepState;
    private readonly SubmissionDedupService? _dedup;

    public FeedingService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTimeService,
        ILogger<FeedingService> logger,
        SleepSessionService sleepSessionService,
        SleepStateSingleton sleepState,
        SubmissionDedupService? dedup = null)
    {
        _contextFactory = contextFactory;
        _realTimeService = realTimeService;
        _logger = logger;
        _sleepSessionService = sleepSessionService;
        _sleepState = sleepState;
        _dedup = dedup;
    }

    public async Task<List<FeedingEntry>> GetAllEntriesAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FeedingEntries
            .OrderByDescending(x => x.DateTime)
            .ThenByDescending(x => x.Id)
            .ToListAsync();
    }

    public async Task<PagedFeedingEntries> GetEntriesAsync(int page = 1, int pageSize = 50, int? hoursBack = 26)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = context.FeedingEntries.AsQueryable();

        // Apply time filter if specified
        if (hoursBack.HasValue)
        {
            var cutoffTime = DateTime.UtcNow.AddHours(-hoursBack.Value); // Use UTC instead of local time
            query = query.Where(x => x.DateTime >= cutoffTime);
        }

        var totalEntries = await query.CountAsync();
        var totalPages = (int)Math.Ceiling((double)totalEntries / pageSize);

        var entries = await query
            .OrderByDescending(x => x.DateTime)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return new PagedFeedingEntries
        {
            Entries = entries,
            CurrentPage = page,
            TotalPages = totalPages,
            TotalEntries = totalEntries,
            PageSize = pageSize,
            HoursBack = hoursBack
        };
    }

    public async Task<FeedingEntry?> GetEntryByIdAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FeedingEntries.FirstOrDefaultAsync(e => e.Id == id);
    }

    /// <summary>
    /// When a feed or nappy is logged within this window of "now", we assume
    /// the user is recording a real-time event and the baby has just woken up,
    /// so the active sleep session (if any) is silently ended. Anything older
    /// than this is treated as a backfilled historical record and the live
    /// sleep state is left alone.
    /// </summary>
    private static readonly TimeSpan AutoEndSleepRecencyWindow = TimeSpan.FromMinutes(5);

    public Task<FeedingEntry> CreateEntryAsync(FeedingEntry entry, Guid? submissionKey = null, DateTime? logged = null)
    {
        // Nonce dedup wraps the whole flow so a tap-twice/retry collapses
        // onto the same FeedingEntry row without running the auto-end-sleep
        // side-effect twice.
        if (_dedup is not null)
        {
            return _dedup.RunIdempotentAsync("feed", submissionKey,
                () => CreateEntryCoreAsync(entry, logged));
        }
        return CreateEntryCoreAsync(entry, logged);
    }

    private async Task<FeedingEntry> CreateEntryCoreAsync(FeedingEntry entry, DateTime? logged)
    {
        // Determine UTC for the recency check up-front so we can branch consistently.
        var entryUtc = entry.DateTime.Kind switch
        {
            DateTimeKind.Utc => entry.DateTime,
            DateTimeKind.Local => entry.DateTime.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(entry.DateTime, DateTimeKind.Local).ToUniversalTime(),
            _ => entry.DateTime.ToUniversalTime()
        };

        // One a phone kept while there was no signal was "now" when it was logged, and not when it arrives.
        // Logged before it was had, the phone's clock is behind, and can't say when they woke.
        var arrived = DateTime.UtcNow;
        var now = logged is { } then && then < arrived && entryUtc <= then + AutoEndSleepRecencyWindow ? then : arrived;
        var ageFromNow = now - entryUtc;
        var isRealTimeRecord = ageFromNow <= AutoEndSleepRecencyWindow;

        // Only end the active sleep session for real-time records. Backfilling
        // a feed or nappy from earlier in the day must NOT wake the baby —
        // historical entries are bookkeeping, not signals about current state.
        if (isRealTimeRecord)
        {
            try
            {
                _logger.LogInformation("FeedingService: Attempting to end sleep session before creating real-time feeding entry");
                var sleepWasEnded = await _sleepSessionService.EndCurrentSleepSessionAsync(now, now < arrived ? entryUtc : null);
                if (sleepWasEnded)
                {
                    _logger.LogInformation("FeedingService: Successfully ended active sleep session");
                    _sleepState.SetAwake();
                    _logger.LogInformation("FeedingService: Updated sleep state to awake");
                }
                else
                {
                    _logger.LogInformation("FeedingService: No active sleep session was found to end");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("FeedingService: Failed to end sleep session when creating feeding entry: {Message}", ex.Message);
            }
        }
        else
        {
            _logger.LogInformation(
                "FeedingService: Skipping auto-end-sleep because entry is historical (age {AgeMinutes:F1} min > {WindowMinutes:F0} min threshold)",
                ageFromNow.TotalMinutes, AutoEndSleepRecencyWindow.TotalMinutes);
        }

        using var context = _contextFactory.CreateDbContext();
        
        // For new entries from UI, ensure ID is 0 so Entity Framework auto-generates it
        // This prevents conflicts with offline sync which uses specific IDs
        if (entry.Id == 0)
        {
            // This is a new entry from the UI - let EF auto-generate the ID
            entry.Id = 0;
        }
        
        // Ensure DateTime is in UTC - this is the core of our timezone handling
        entry.DateTime = entry.DateTime.Kind switch
        {
            DateTimeKind.Utc => entry.DateTime,
            DateTimeKind.Local => entry.DateTime.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(entry.DateTime, DateTimeKind.Local).ToUniversalTime(),
            _ => entry.DateTime.ToUniversalTime()
        };
        
        entry.CreatedAt = DateTime.UtcNow;
        entry.UpdatedAt = DateTime.UtcNow;
        
        try
        {
            context.FeedingEntries.Add(entry);
            await context.SaveChangesAsync();
            
            // Notify about the new entry via server push (much faster than polling)
            await _realTimeService.NotifyFeedingEntryAddedAsync(entry.Id, "User");
            _logger.LogInformation("FeedingService created entry {EntryId} and sent server-push notification", entry.Id);
            
            return entry;
        }
        catch (ArgumentException ex) when (ex.Message.Contains("same key has already been added"))
        {
            // Handle ID collision - this can happen with parallel offline sync
            _logger.LogWarning("ID collision when creating entry {EntryId}, retrying with auto-generated ID", entry.Id);
            
            // Reset ID to 0 and try again
            entry.Id = 0;
            context.FeedingEntries.Add(entry);
            await context.SaveChangesAsync();
            
            await _realTimeService.NotifyFeedingEntryAddedAsync(entry.Id, "User");
            _logger.LogInformation("FeedingService created entry {EntryId} after ID collision retry", entry.Id);
            
            return entry;
        }
    }

    public async Task<FeedingEntry> UpdateEntryAsync(FeedingEntry entry)
    {
        using var context = _contextFactory.CreateDbContext();
        
        // Ensure DateTime values are in UTC for PostgreSQL
        // Handle all possible DateTime.Kind values properly
        entry.DateTime = entry.DateTime.Kind switch
        {
            DateTimeKind.Utc => entry.DateTime,
            DateTimeKind.Local => entry.DateTime.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(entry.DateTime, DateTimeKind.Local).ToUniversalTime(),
            _ => entry.DateTime.ToUniversalTime()
        };
        
        entry.UpdatedAt = DateTime.UtcNow;

        context.Entry(entry).State = EntityState.Modified;
        await context.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
        return entry;
    }

    public async Task SoftDeleteEntryAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var entry = await context.FeedingEntries.FindAsync(id);
        if (entry != null)
        {
            entry.IsDeleted = true;
            entry.DeletedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
            await _realTimeService.NotifyDataChanged();
        }
    }

    // For admin purposes - get all including deleted
    public async Task<List<FeedingEntry>> GetAllEntriesIncludingDeletedAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FeedingEntries
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .OrderByDescending(x => x.DateTime)
            .ThenByDescending(x => x.Id)
            .ToListAsync();
    }

    public async Task RestoreEntryAsync(int id)
    {
        using var context = _contextFactory.CreateDbContext();
        var entry = await context.FeedingEntries
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .FirstOrDefaultAsync(x => x.Id == id);

        if (entry != null)
        {
            entry.IsDeleted = false;
            entry.DeletedAt = null;
            await context.SaveChangesAsync();
            await _realTimeService.NotifyDataChanged();
        }
    }

    /// <summary>
    /// Gets feeding entries within a UTC date range, optionally including soft-deleted records.
    /// </summary>
    public async Task<List<FeedingEntry>> GetEntriesInRangeAsync(DateTime start, DateTime end, bool includeDeleted = false)
    {
        using var context = _contextFactory.CreateDbContext();
        var query = includeDeleted
            ? context.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted])
            : context.FeedingEntries.AsQueryable();
        var found = await query
            .AsNoTracking()
            .Where(e => e.DateTime >= start && e.DateTime <= end)
            .OrderByDescending(e => e.DateTime)
            .ToListAsync();
        var milks = found.Where(e => e.OtherMilkFoodId != null).Select(e => e.OtherMilkFoodId!.Value).Distinct().ToList();
        if (milks.Count > 0)
        {
            var names = await context.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).Where(f => milks.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name);
            foreach (var e in found.Where(e => e.OtherMilkFoodId != null)) e.MilkName = names.GetValueOrDefault(e.OtherMilkFoodId!.Value);
        }

        return found;
    }

    /// <summary>
    /// Clears all existing data and seeds with realistic test data including standalone temperature measurements
    /// </summary>
    public async Task ClearAndSeedRealisticDataAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        
        // Clear existing data
        var existingMeasurements = await context.Measurements.IgnoreQueryFilters([FeedingContext.Deleted]).ToListAsync();
        var existingEntries = await context.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted]).ToListAsync();
        context.Measurements.RemoveRange(existingMeasurements);
        context.FeedingEntries.RemoveRange(existingEntries);
        await context.SaveChangesAsync();

        // Generate realistic data for the last 48 hours
        var sampleEntries = GenerateRealisticSampleData();
        context.FeedingEntries.AddRange(sampleEntries);
        
        // Generate standalone measurements (Australian medical standards)
        var temperatureMeasurements = GenerateStandaloneTemperatureMeasurements();
        var weightMeasurements = GenerateStandaloneWeightMeasurements();
        var heightMeasurements = GenerateStandaloneHeightMeasurements();
        var growthMeasurements = GenerateStandaloneGrowthMeasurements();
        
        context.TemperatureMeasurements.AddRange(temperatureMeasurements);
        context.WeightMeasurements.AddRange(weightMeasurements);
        context.HeightMeasurements.AddRange(heightMeasurements);
        context.GrowthMeasurements.AddRange(growthMeasurements);
        
        await context.SaveChangesAsync();
    }

    private List<FeedingEntry> GenerateRealisticSampleData()
    {
        var entries = new List<FeedingEntry>();
        var random = new Random();
        var now = DateTime.UtcNow; // Use UTC time
        
        var colors = new[] { "Y Yellow", "GB Greenish brown", "B Black", "P Pale", "BL Blood" };
        var suckingCodes = new[] { "A", "B", "C", "D", "E" };
        var clinicalComments = new[]
        {
            "Good feeding session", "Excellent attachment", "Sleepy baby", "Very hungry", 
            "Needed encouragement", "Fed well", "Good intake", "Settled after feed",
            "Required assistance", "Strong suck", "Good positioning", "Calm feed",
            "Active baby", "Some resistance initially", "Fed to satisfaction"
        };

        // Generate entries for the last 48 hours
        var currentTime = now;
        var endTime = now.AddHours(-48);

        while (currentTime > endTime)
        {
            // Feeding frequency: Every 2-4 hours with some variation
            var nextFeedInterval = random.Next(90, 300); // 1.5 to 5 hours in minutes
            currentTime = currentTime.AddMinutes(-nextFeedInterval);

            if (currentTime <= endTime) break;

            var entry = new FeedingEntry
            {
                DateTime = currentTime,
                ClinicalComments = clinicalComments[random.Next(clinicalComments.Length)]
            };

            // Determine feeding method (realistic patterns)
            var feedingType = random.Next(100);
            if (feedingType < 40) // 40% BF only
            {
                entry.IsBF = true;
                entry.SuckingCode = suckingCodes[random.Next(suckingCodes.Length)];
            }
            else if (feedingType < 60) // 20% EBM only
            {
                entry.IsEBM = true;
                entry.AmountEBM = (random.Next(20, 80)).ToString();
            }
            else if (feedingType < 75) // 15% IF only
            {
                entry.IsIF = true;
                entry.AmountFormula = (random.Next(30, 90)).ToString();
            }
            else if (feedingType < 85) // 10% BF + EBM
            {
                entry.IsBF = true;
                entry.IsEBM = true;
                entry.SuckingCode = suckingCodes[random.Next(suckingCodes.Length)];
                entry.AmountEBM = (random.Next(15, 40)).ToString();
            }
            else if (feedingType < 95) // 10% BF + IF
            {
                entry.IsBF = true;
                entry.IsIF = true;
                entry.SuckingCode = suckingCodes[random.Next(suckingCodes.Length)];
                entry.AmountFormula = (random.Next(20, 50)).ToString();
            }
            else // 5% EBM + IF
            {
                entry.IsEBM = true;
                entry.IsIF = true;
                entry.AmountEBM = (random.Next(15, 35)).ToString();
                entry.AmountFormula = (random.Next(15, 35)).ToString();
            }

            // Add nappy information (70% chance of wet, 40% chance of dirty)
            if (random.Next(100) < 70)
            {
                entry.WetNappies = (NappiesType)random.Next(3); // S, M, or L
            }

            if (random.Next(100) < 40)
            {
                entry.DirtyNappies = (NappiesType)random.Next(3); // S, M, or L
                entry.NappiesColour = colors[random.Next(colors.Length)];
            }

            // Bowels (80% chance)
            if (random.Next(100) < 80)
            {
                entry.Bowels = (BowelsType)random.Next(2); // Wet or Dry
            }

            // Vitamin D administration (realistic pattern - not every feed)
            // More likely in morning feeds and first feeds of the day
            var hourOfDay = currentTime.Hour;
            if (hourOfDay >= 6 && hourOfDay <= 12) // Morning hours
            {
                entry.VitaminDAdministered = random.Next(100) < 30; // 30% chance in morning
            }
            else
            {
                entry.VitaminDAdministered = random.Next(100) < 10; // 10% chance other times
            }

            entries.Add(entry);
        }

        return entries;
    }

    private List<TemperatureMeasurement> GenerateStandaloneTemperatureMeasurements()
    {
        var measurements = new List<TemperatureMeasurement>();
        var random = new Random();
        var now = DateTime.UtcNow;
        
        // Generate temperature measurements at different times (not tied to feeding)
        var measurementTimes = new[]
        {
            now.AddHours(-2),   // 2 hours ago
            now.AddHours(-8),   // 8 hours ago  
            now.AddHours(-14),  // 14 hours ago
            now.AddHours(-22),  // 22 hours ago
            now.AddHours(-30),   // 30 hours ago
            now.AddHours(-38),  // 38 hours ago
        };

        var temperatureMethods = Enum.GetValues<TemperatureMethod>();

        foreach (var measurementTime in measurementTimes)
        {
            // Most temperatures should be normal, some elevated
            var tempRoll = random.Next(100);
            decimal temperature;
            
            if (tempRoll < 70) // 70% normal
                temperature = (decimal)(36.1 + random.NextDouble() * 1.1); // 36.1 - 37.2°C
            else if (tempRoll < 90) // 20% slightly elevated
                temperature = (decimal)(37.2 + random.NextDouble() * 0.8); // 37.2 - 38.0°C
            else // 10% high fever
                temperature = (decimal)(38.0 + random.NextDouble() * 1.5); // 38.0 - 39.5°C

            var measurement = new TemperatureMeasurement
            {
                DateTime = measurementTime,
                TemperatureCelsius = Math.Round(temperature, 1),
                Method = temperatureMethods[random.Next(temperatureMethods.Length)],
                BodyLocation = random.Next(3) switch
                {
                    0 => "Left ear",
                    1 => "Right ear", 
                    _ => "Forehead"
                },
                RoomTemperature = (decimal)(20.0 + random.NextDouble() * 6.0), // 20-26°C
                Clothing = random.Next(3) switch
                {
                    0 => "Light bodysuit",
                    1 => "Sleeper and blanket",
                    _ => "Just nappy"
                },
                Notes = random.Next(5) switch
                {
                    0 => "Routine temperature check",
                    1 => "Baby felt warm to touch",
                    2 => "Pre-medication temperature",
                    3 => "Post-bath measurement",
                    _ => "Regular monitoring"
                }
            };

            measurements.Add(measurement);
        }

        return measurements;
    }

    private List<WeightMeasurement> GenerateStandaloneWeightMeasurements()
    {
        var measurements = new List<WeightMeasurement>();
        var random = new Random();
        var now = DateTime.UtcNow;
        
        // Generate weight measurements (Australian medical standards)
        var measurementTimes = new[]
        {
            now.AddDays(-1),   // Yesterday
            now.AddDays(-3),   // 3 days ago
            now.AddDays(-7),   // 1 week ago  
            now.AddDays(-14),  // 2 weeks ago
            now.AddDays(-21),  // 3 weeks ago
        };

        var scaleTypes = Enum.GetValues<WeightScaleType>();

        // Starting weight around 3.2kg, with realistic growth pattern
        var currentWeight = 3200m; // grams
        
        for (int i = measurementTimes.Length - 1; i >= 0; i--)
        {
            var measurementTime = measurementTimes[i];
            
            // Add realistic weight gain (10-30g per day for newborns)
            if (i > 0)  // Changed from "i < measurementTimes.Length - 1" to avoid index issues
            {
                var daysSince = (measurementTimes[i - 1] - measurementTime).TotalDays;
                var weightGain = (decimal)(random.NextDouble() * 20 + 10) * (decimal)daysSince;
                currentWeight += weightGain;
            }

            var measurement = new WeightMeasurement
            {
                DateTime = measurementTime,
                WeightGrams = Math.Round(currentWeight, 1),
                IsClothed = random.Next(2) == 0,
                ScaleType = scaleTypes[random.Next(scaleTypes.Length)],
                ClothingWeightGrams = random.Next(2) == 0 ? random.Next(30, 80) : null,
                ClothingDescription = random.Next(3) switch
                {
                    0 => "Nappy only",
                    1 => "Nappy and bodysuit",
                    _ => "Light clothing"
                },
                Notes = random.Next(5) switch
                {
                    0 => "Regular weight check",
                    1 => "Good weight gain",
                    2 => "Pre-feeding measurement",
                    3 => "Weekly monitoring",
                    _ => "Growth tracking"
                }
            };

            measurements.Add(measurement);
        }

        return measurements;
    }

    private List<HeightMeasurement> GenerateStandaloneHeightMeasurements()
    {
        var measurements = new List<HeightMeasurement>();
        var random = new Random();
        var now = DateTime.UtcNow;
        
        // Generate height measurements (Australian medical standards)
        var measurementTimes = new[]
        {
            now.AddDays(-2),   // 2 days ago
            now.AddDays(-7),   // 1 week ago  
            now.AddDays(-14),  // 2 weeks ago
            now.AddDays(-28),  // 4 weeks ago
        };

        var heightMethods = Enum.GetValues<HeightMeasureMethod>();

        // Starting height around 50cm, with realistic growth
        var currentHeight = 50.0m; // cm
        
        for (int i = measurementTimes.Length - 1; i >= 0; i--)
        {
            var measurementTime = measurementTimes[i];
            
            // Add realistic height gain (0.5-1cm per week for newborns)
            if (i > 0)  // Changed from "i < measurementTimes.Length - 1" to avoid index issues
            {
                var weeksSince = (measurementTimes[i - 1] - measurementTime).TotalDays / 7;
                var heightGain = (decimal)(random.NextDouble() * 0.5 + 0.5) * (decimal)weeksSince;
                currentHeight += heightGain;
            }

            var measurement = new HeightMeasurement
            {
                DateTime = measurementTime,
                HeightCentimetres = Math.Round(currentHeight, 1),
                IsMeasuredLyingDown = true, // Always lying down for infants
                Method = heightMethods[random.Next(heightMethods.Length)],
                WasCooperative = random.Next(3) != 0, // 67% cooperative
                NumberOfMeasurements = random.Next(1, 4), // 1-3 measurements
                Notes = random.Next(5) switch
                {
                    0 => "Routine length measurement",
                    1 => "Good cooperation during measurement",
                    2 => "Measured lying flat",
                    3 => "Growth monitoring",
                    _ => "Standard length check"
                }
            };

            measurements.Add(measurement);
        }

        return measurements;
    }

    private List<GrowthMeasurement> GenerateStandaloneGrowthMeasurements()
    {
        var measurements = new List<GrowthMeasurement>();
        var random = new Random();
        var now = DateTime.UtcNow;
        
        // Generate growth check measurements (combined weight + height)
        var measurementTimes = new[]
        {
            now.AddDays(-5),   // 5 days ago (recent checkup)
            now.AddDays(-21),  // 3 weeks ago (previous checkup)
        };

        var currentWeight = 3400m; // grams
        var currentHeight = 51.5m; // cm
        
        for (int i = measurementTimes.Length - 1; i >= 0; i--)
        {
            var measurementTime = measurementTimes[i];
            
            // Progressive growth for growth checks
            if (i > 0)
            {
                var daysSince = (measurementTimes[i - 1] - measurementTime).TotalDays;
                currentWeight += (decimal)(random.NextDouble() * 15 + 10) * (decimal)daysSince; // 10-25g/day
                currentHeight += (decimal)(random.NextDouble() * 0.1 + 0.05) * (decimal)daysSince / 7; // weekly growth
            }

            var measurement = new GrowthMeasurement
            {
                DateTime = measurementTime,
                WeightGrams = Math.Round(currentWeight, 1),
                HeightCentimetres = Math.Round(currentHeight, 1),
                IsClothed = false, // Usually naked for accurate growth checks
                IsMeasuredLyingDown = true,
                ScaleType = WeightScaleType.HospitalGrade,
                HeightMethod = HeightMeasureMethod.HospitalInfantometer,
                HeadCircumferenceCm = Math.Round(35.0m + (decimal)(random.NextDouble() * 2), 1), // 35-37cm typical
                Notes = random.Next(3) switch
                {
                    0 => "Regular growth check - excellent progress",
                    1 => "Comprehensive growth assessment",
                    _ => "Routine developmental measurement"
                }
            };

            measurements.Add(measurement);
        }

        return measurements;
    }

    #region Vitamin D Administration Tracking

    /// <summary>
    /// Get Vitamin D administration summary
    /// </summary>
    public async Task<VitaminDSummary> GetVitaminDSummaryAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        
        var utcNow = DateTime.UtcNow;
        var todayStart = utcNow.Date;
        var last7DaysStart = utcNow.AddDays(-7);
        
        var allVitaminDEntries = await context.FeedingEntries
            .Where(e => e.VitaminDAdministered && !e.IsDeleted)
            .OrderByDescending(e => e.DateTime)
            .ToListAsync();
        
        var todayEntries = allVitaminDEntries
            .Where(e => e.DateTime >= todayStart)
            .ToList();
        
        var last7DaysEntries = allVitaminDEntries
            .Where(e => e.DateTime >= last7DaysStart)
            .ToList();
        
        var lastAdministration = allVitaminDEntries.FirstOrDefault();
        
        return new VitaminDSummary
        {
            AdministerationsToday = todayEntries.Count,
            AdministerationsLast7Days = last7DaysEntries.Count,
            TotalAdministrations = allVitaminDEntries.Count,
            LastAdministration = lastAdministration?.DateTime
        };
    }

    #endregion

    #region Database Information

    /// <summary>
    /// Get database information for admin/debugging purposes
    /// </summary>
    public async Task<DatabaseInfo> GetDatabaseInfoAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        
        var totalEntries = await context.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted]).CountAsync();
        var activeEntries = await context.FeedingEntries.CountAsync();
        var deletedEntries = totalEntries - activeEntries;
        
        var isInMemory = !context.Database.IsRelational();
        var databaseName = isInMemory ? "InMemory" : "PostgreSQL";
        
        return new DatabaseInfo
        {
            DatabaseName = databaseName,
            IsInMemoryDatabase = isInMemory,
            TotalEntries = totalEntries,
            ActiveEntries = activeEntries,
            DeletedEntries = deletedEntries,
            CanMigrate = !isInMemory
        };
    }

    #endregion

    #region Sample Data Generation

    /// <summary>
    /// Seeds basic sample data for testing
    /// </summary>
    public async Task SeedSampleDataAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        
        // Only seed if there are no existing entries
        var existingCount = await context.FeedingEntries.CountAsync();
        if (existingCount > 0) return;
        
        var sampleEntries = new List<FeedingEntry>
        {
            new FeedingEntry
            {
                DateTime = DateTime.UtcNow.AddMinutes(-30),
                IsBF = true,
                SuckingCode = "E",
                WetNappies = NappiesType.M,
                Bowels = BowelsType.Wet,
                ClinicalComments = "Good feeding session",
                VitaminDAdministered = true
            },
            new FeedingEntry
            {
                DateTime = DateTime.UtcNow.AddHours(-3),
                IsEBM = true,
                AmountEBM = "45",
                WetNappies = NappiesType.L,
                DirtyNappies = NappiesType.S,
                NappiesColour = "Y Yellow",
                Bowels = BowelsType.Wet,
                ClinicalComments = "Fed well, settled after feed"
            },
            new FeedingEntry
            {
                DateTime = DateTime.UtcNow.AddHours(-6),
                IsIF = true,
                AmountFormula = "60",
                WetNappies = NappiesType.M,
                Bowels = BowelsType.Dry,
                ClinicalComments = "Took full bottle"
            }
        };
        
        context.FeedingEntries.AddRange(sampleEntries);
        await context.SaveChangesAsync();
    }

    #endregion

    #region Timing and Summary Information

    /// <summary>
    /// Get timing summary for display
    /// </summary>
    public async Task<TimingSummary> GetTimingSummaryAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        
        var lastFeedEntry = await context.FeedingEntries
            .Where(e => e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null)
            .OrderByDescending(e => e.DateTime)
            .FirstOrDefaultAsync();

        var lastNappyEntry = await context.FeedingEntries
            .Where(e => e.WetNappies.HasValue || e.DirtyNappies.HasValue)
            .OrderByDescending(e => e.DateTime)
            .FirstOrDefaultAsync();

        var summary = new TimingSummary();

        if (lastFeedEntry != null)
        {
            summary.LastFeedTime = lastFeedEntry.DateTime;
            summary.TimeSinceLastFeed = FormatTimeDifference(DateTime.UtcNow - lastFeedEntry.DateTime);
        }
        else
        {
            summary.TimeSinceLastFeed = "No feeds recorded";
        }

        if (lastNappyEntry != null)
        {
            summary.LastNappyTime = lastNappyEntry.DateTime;
            summary.TimeSinceLastNappyChange = FormatTimeDifference(DateTime.UtcNow - lastNappyEntry.DateTime);
        }
        else
        {
            summary.TimeSinceLastNappyChange = "No nappy changes recorded";
        }

        return summary;
    }

    /// <summary>
    /// Format time difference for user display
    /// </summary>
    private string FormatTimeDifference(TimeSpan difference)
    {
        if (difference.TotalMinutes < 1)
            return "Just now";
        else if (difference.TotalMinutes < 60)
            return $"{(int)difference.TotalMinutes}m";
        else if (difference.TotalHours < 24)
            return $"{(int)difference.TotalHours}h {difference.Minutes}m";
        else
            return $"{(int)difference.TotalDays}d {difference.Hours}h";
    }

    #endregion

    #region Next Feed Prediction

    /// <summary>
    /// Get the most recent feeding entry (with actual feeding, not just nappy changes)
    /// </summary>
    public async Task<FeedingEntry?> GetMostRecentFeedingEntryAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FeedingEntries
            .AsNoTracking()
            .Where(e => !e.IsDeleted && (e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null))
            .OrderByDescending(e => e.DateTime)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// Returns the most recent entry that recorded a nappy change (wet or dirty).
    /// One focused top-1 query — used by the v4 NowCard to avoid re-scanning the
    /// table after <see cref="GetTimingSummaryAsync"/>.
    /// </summary>
    public async Task<FeedingEntry?> GetMostRecentNappyEntryAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        return await context.FeedingEntries
            .AsNoTracking()
            .Where(e => !e.IsDeleted && (e.WetNappies.HasValue || e.DirtyNappies.HasValue))
            .OrderByDescending(e => e.DateTime)
            .FirstOrDefaultAsync();
    }

    // Next-feed prediction removed 2026-05-17. A naive average-of-last-N-feeds
    // model is unreliable enough to be actively misleading (one long stretch
    // skews everything, doesn't account for BF vs solids, ignores time-of-day).
    // A real prediction would need a multi-variate time-series model on BF +
    // solids + sleep patterns. Until then, the dashboard "Since last feed"
    // tile + urgency band is the honest answer.

    #endregion
}

/// <summary>
/// Database information for admin/debugging purposes
/// </summary>
public class DatabaseInfo
{
    public string DatabaseName { get; set; } = string.Empty;
    public bool IsInMemoryDatabase { get; set; }
    public int TotalEntries { get; set; }
    public int ActiveEntries { get; set; }
    public int DeletedEntries { get; set; }
    public bool CanMigrate { get; set; }
}

/// <summary>
/// Timing summary information for display above the table
/// </summary>
public class TimingSummary
{
    public string TimeSinceLastFeed { get; set; } = string.Empty;
    public string TimeSinceLastNappyChange { get; set; } = string.Empty;
    public DateTime? LastFeedTime { get; set; }
    public DateTime? LastNappyTime { get; set; }
}

/// <summary>
/// Paged feeding entries result
/// </summary>
public class PagedFeedingEntries
{
    public List<FeedingEntry> Entries { get; set; } = new();
    public int CurrentPage { get; set; }
    public int TotalPages { get; set; }
    public int TotalEntries { get; set; }
    public int PageSize { get; set; }
    public int? HoursBack { get; set; }
    public bool HasPreviousPage => CurrentPage > 1;
    public bool HasNextPage => CurrentPage < TotalPages;
}

/// <summary>
/// Vitamin D administration summary model
/// </summary>
public class VitaminDSummary
{
    public int AdministerationsToday { get; set; }
    public int AdministerationsLast7Days { get; set; }
    public int TotalAdministrations { get; set; }
    public DateTime? LastAdministration { get; set; }
    
    public string LastAdministrationDisplay => LastAdministration.HasValue
        ? $"{LastAdministration.Value.ToLocalTime():dd/MM/yy HH:mm}"
        : "Never";
        
    public bool AdministereredTodayAlready => AdministerationsToday > 0;
    public bool NeedsReminder => AdministerationsToday == 0;
}

// NextFeedPrediction class removed 2026-05-17 along with its calculation
// path on FeedingService — see the // comment near GetMostRecentFeedingEntryAsync
// above for the rationale.