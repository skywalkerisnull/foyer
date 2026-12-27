using Feeding.Data;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public class SleepAnalyticsService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<SleepAnalyticsService> _logger;

    public SleepAnalyticsService(
        IDbContextFactory<FeedingContext> contextFactory,
        ILogger<SleepAnalyticsService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets total sleep hours within a date range.
    /// </summary>
    public async Task<decimal> GetTotalSleepHoursAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd && s.DurationMinutes.HasValue)
            .ToListAsync();

        var totalMinutes = sessions.Sum(s => s.DurationMinutes ?? 0);
        var totalHours = (decimal)totalMinutes / 60;

        _logger.LogInformation("SleepAnalyticsService: Total sleep hours {Hours} for period {Start} to {End}",
            totalHours, normalizedStart, normalizedEnd);

        return totalHours;
    }

    /// <summary>
    /// Gets the number of sleep sessions within a date range.
    /// </summary>
    public async Task<int> GetSessionCountAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var count = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd)
            .CountAsync();

        _logger.LogInformation("SleepAnalyticsService: Session count {Count} for period {Start} to {End}",
            count, normalizedStart, normalizedEnd);

        return count;
    }

    /// <summary>
    /// Gets the average duration of sleep sessions within a date range.
    /// </summary>
    public async Task<decimal?> GetAverageDurationAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd && s.DurationMinutes.HasValue)
            .Select(s => s.DurationMinutes!.Value)
            .ToListAsync();

        if (sessions.Count == 0)
        {
            _logger.LogInformation("SleepAnalyticsService: No sessions found for average duration calculation");
            return null;
        }

        var averageMinutes = (decimal)sessions.Average();

        _logger.LogInformation("SleepAnalyticsService: Average duration {Minutes} minutes for period {Start} to {End}",
            averageMinutes, normalizedStart, normalizedEnd);

        return averageMinutes;
    }

    /// <summary>
    /// Gets sleep data grouped by hour of day to show sleep patterns throughout the day.
    /// Returns a dictionary with hour (0-23) as key and total minutes slept in that hour as value.
    /// Converts UTC times to user's local timezone before grouping by hour.
    /// </summary>
    public async Task<Dictionary<int, int>> GetSleepByTimeOfDayAsync(DateTime startDate, DateTime endDate, TimeSpan? userTimezoneOffset = null)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd)
            .ToListAsync();

        var timeOfDayBreakdown = new Dictionary<int, int>();

        // Initialize all hours to 0
        for (int hour = 0; hour < 24; hour++)
        {
            timeOfDayBreakdown[hour] = 0;
        }

        // Accumulate sleep minutes for each hour
        foreach (var session in sessions)
        {
            if (!session.EndTime.HasValue)
            {
                // Skip ongoing sessions
                continue;
            }

            // Convert UTC times to user's local timezone
            var startLocal = userTimezoneOffset.HasValue 
                ? session.StartTime.Add(userTimezoneOffset.Value)
                : session.StartTime;
            var endLocal = userTimezoneOffset.HasValue 
                ? session.EndTime.Value.Add(userTimezoneOffset.Value)
                : session.EndTime.Value;

            var current = startLocal;
            var end = endLocal;

            while (current < end)
            {
                var hour = current.Hour;
                var nextHourStart = current.Date.AddHours(hour + 1);

                // Calculate how many minutes of this session fall within this hour
                var sessionEndInThisHour = end < nextHourStart ? end : nextHourStart;
                var minutesInThisHour = (int)(sessionEndInThisHour - current).TotalMinutes;

                timeOfDayBreakdown[hour] += minutesInThisHour;

                // Move to the next hour
                current = nextHourStart;
            }
        }

        _logger.LogInformation("SleepAnalyticsService: Calculated sleep by time of day for period {Start} to {End}",
            normalizedStart, normalizedEnd);

        return timeOfDayBreakdown;
    }

    /// <summary>
    /// Gets detailed sleep summary for a date range.
    /// </summary>
    public async Task<SleepSummary> GetSleepSummaryAsync(DateTime startDate, DateTime endDate)
    {
        var totalHours = await GetTotalSleepHoursAsync(startDate, endDate);
        var sessionCount = await GetSessionCountAsync(startDate, endDate);
        var averageDuration = await GetAverageDurationAsync(startDate, endDate);
        var timeOfDay = await GetSleepByTimeOfDayAsync(startDate, endDate);

        return new SleepSummary
        {
            TotalSleepHours = totalHours,
            SessionCount = sessionCount,
            AverageDurationMinutes = averageDuration,
            SleepByHourOfDay = timeOfDay,
            DateRange = new { StartDate = startDate, EndDate = endDate }
        };
    }

    /// <summary>
    /// Gets daily sleep summary (last 24 hours).
    /// </summary>
    public async Task<SleepSummary> GetDailySleepSummaryAsync()
    {
        var endDate = DateTime.UtcNow;
        var startDate = endDate.AddDays(-1);
        return await GetSleepSummaryAsync(startDate, endDate);
    }

    /// <summary>
    /// Gets weekly sleep summary (last 7 days).
    /// </summary>
    public async Task<SleepSummary> GetWeeklySleepSummaryAsync()
    {
        var endDate = DateTime.UtcNow;
        var startDate = endDate.AddDays(-7);
        return await GetSleepSummaryAsync(startDate, endDate);
    }

    /// <summary>
    /// Gets monthly sleep summary (last 30 days).
    /// </summary>
    public async Task<SleepSummary> GetMonthlySleepSummaryAsync()
    {
        var endDate = DateTime.UtcNow;
        var startDate = endDate.AddDays(-30);
        return await GetSleepSummaryAsync(startDate, endDate);
    }

    /// <summary>
    /// Gets daily sleep data for charting (number of sleeps and total hours per day).
    /// </summary>
    public async Task<List<DailySleepData>> GetDailySleepDataAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd && s.DurationMinutes.HasValue)
            .ToListAsync();

        var dailyData = new Dictionary<DateTime, DailySleepData>();

        foreach (var session in sessions)
        {
            var dateKey = session.StartTime.Date;
            if (!dailyData.ContainsKey(dateKey))
            {
                dailyData[dateKey] = new DailySleepData { Date = dateKey };
            }

            dailyData[dateKey].SessionCount++;
            dailyData[dateKey].TotalMinutes += session.DurationMinutes ?? 0;
        }

        return dailyData.Values.OrderBy(d => d.Date).ToList();
    }

    /// <summary>
    /// Gets sleep session durations distribution for frequency analysis.
    /// </summary>
    public async Task<Dictionary<string, int>> GetSleepDurationDistributionAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd && s.DurationMinutes.HasValue)
            .Select(s => s.DurationMinutes!.Value)
            .ToListAsync();

        var distribution = new Dictionary<string, int>
        {
            { "0-15 min", 0 },
            { "15-30 min", 0 },
            { "30-60 min", 0 },
            { "60-120 min", 0 },
            { "120+ min", 0 }
        };

        foreach (var duration in sessions)
        {
            if (duration < 15)
                distribution["0-15 min"]++;
            else if (duration < 30)
                distribution["15-30 min"]++;
            else if (duration < 60)
                distribution["30-60 min"]++;
            else if (duration < 120)
                distribution["60-120 min"]++;
            else
                distribution["120+ min"]++;
        }

        return distribution;
    }

    /// <summary>
    /// Gets time between consecutive sleep sessions (intervals).
    /// </summary>
    public async Task<List<int>> GetSleepIntervalsAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd && s.EndTime.HasValue)
            .OrderBy(s => s.StartTime)
            .ToListAsync();

        var intervals = new List<int>();

        for (int i = 0; i < sessions.Count - 1; i++)
        {
            var currentSessionEnd = sessions[i].EndTime!.Value;
            var nextSessionStart = sessions[i + 1].StartTime;
            var intervalMinutes = (int)(nextSessionStart - currentSessionEnd).TotalMinutes;
            
            if (intervalMinutes >= 0) // Only count positive intervals
            {
                intervals.Add(intervalMinutes);
            }
        }

        return intervals;
    }

    /// <summary>
    /// Gets the longest and shortest sleep sessions within a date range.
    /// </summary>
    public async Task<(int? Longest, int? Shortest)> GetSleepExtramesAsync(DateTime startDate, DateTime endDate)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var durations = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd && s.DurationMinutes.HasValue)
            .Select(s => s.DurationMinutes!.Value)
            .ToListAsync();

        if (durations.Count == 0)
            return (null, null);

        return (durations.Max(), durations.Min());
    }

    /// <summary>
    /// Gets sleep sessions grouped by date.
    /// </summary>
    public async Task<Dictionary<DateTime, List<SleepSessionData>>> GetSleepSessionsByDateAsync(DateTime startDate, DateTime endDate, TimeSpan? userTimezoneOffset = null)
    {
        using var context = _contextFactory.CreateDbContext();

        var normalizedStart = NormalizeToUtc(startDate);
        var normalizedEnd = NormalizeToUtc(endDate);

        var sessions = await context.SleepSessions
            .Where(s => s.StartTime >= normalizedStart && s.StartTime <= normalizedEnd)
            .OrderBy(s => s.StartTime)
            .ToListAsync();

        // Group by LOCAL date (not UTC date) to ensure sessions appear under the correct day for the user's timezone
        var grouped = sessions
            .GroupBy(s => 
            {
                var localStartTime = userTimezoneOffset.HasValue 
                    ? s.StartTime.Add(userTimezoneOffset.Value)
                    : s.StartTime;
                return localStartTime.Date;
            })
            .OrderByDescending(g => g.Key)
            .ToDictionary(
                g => g.Key,
                g => g.Select(s => new SleepSessionData
                {
                    Id = s.Id,
                    StartTime = s.StartTime,
                    EndTime = s.EndTime,
                    DurationMinutes = s.DurationMinutes,
                    IsOngoing = !s.EndTime.HasValue
                }).ToList()
            );

        return grouped;
    }

    private DateTime NormalizeToUtc(DateTime dateTime)
    {
        return dateTime.Kind == DateTimeKind.Local
            ? dateTime.ToUniversalTime()
            : dateTime;
    }
}

/// <summary>
/// Sleep summary data model.
/// </summary>
public class SleepSummary
{
    public decimal TotalSleepHours { get; set; }
    public int SessionCount { get; set; }
    public decimal? AverageDurationMinutes { get; set; }
    public Dictionary<int, int> SleepByHourOfDay { get; set; } = new();
    public object? DateRange { get; set; }

    /// <summary>
    /// Gets the most common sleep hour.
    /// </summary>
    public int? MostCommonSleepHour
    {
        get
        {
            if (SleepByHourOfDay.Count == 0)
                return null;

            return SleepByHourOfDay.OrderByDescending(x => x.Value).First().Key;
        }
    }

    /// <summary>
    /// Formats total sleep hours for display.
    /// </summary>
    public string FormattedTotalSleep
    {
        get
        {
            var hours = (int)TotalSleepHours;
            var minutes = (int)((TotalSleepHours - hours) * 60);
            return $"{hours}h {minutes}m";
        }
    }

    /// <summary>
    /// Formats average duration for display.
    /// </summary>
    public string FormattedAverageDuration
    {
        get
        {
            if (!AverageDurationMinutes.HasValue)
                return "N/A";

            var minutes = (int)AverageDurationMinutes.Value;
            var seconds = (int)(((decimal)AverageDurationMinutes.Value - minutes) * 60);
            return $"{minutes}m {seconds}s";
        }
    }
}

/// <summary>
/// Daily sleep data for charting.
/// </summary>
public class DailySleepData
{
    public DateTime Date { get; set; }
    public int SessionCount { get; set; }
    public int TotalMinutes { get; set; }

    public decimal TotalHours => (decimal)TotalMinutes / 60;
    public decimal AverageDurationMinutes => SessionCount > 0 ? (decimal)TotalMinutes / SessionCount : 0;

    public string FormattedTotal
    {
        get
        {
            var hours = TotalMinutes / 60;
            var mins = TotalMinutes % 60;
            return $"{hours}h {mins}m";
        }
    }

    public string FormattedDate => Date.ToString("ddd MMM d");
}

/// <summary>
/// Sleep session data for display.
/// </summary>
public class SleepSessionData
{
    public int Id { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public int? DurationMinutes { get; set; }
    public bool IsOngoing { get; set; }

    public string FormattedDuration
    {
        get
        {
            if (!DurationMinutes.HasValue)
                return "Ongoing";

            var hours = DurationMinutes.Value / 60;
            var mins = DurationMinutes.Value % 60;
            return hours > 0 ? $"{hours}h {mins}m" : $"{mins}m";
        }
    }
}
