using Microsoft.Extensions.Logging;

namespace Feeding.Services;

public interface ITimezoneSessionService
{
    string? TimezoneName { get; }
    int? TimezoneOffsetMinutes { get; }
    bool IsTimezoneDetected { get; }
    bool IsUsingAestFallback { get; }
    void SetTimezone(string timezoneName, int offsetMinutes);
    DateTime ConvertUtcToUserLocal(DateTime utcDateTime);
    DateTime ConvertUserLocalToUtc(DateTime localDateTime);
    string FormatUtcForUserDisplay(DateTime utcDateTime);
    (string date, string time) ConvertUtcToSeparateUserLocal(DateTime utcDateTime);
    DateTime ConvertSeparateUserLocalToUtc(string dateString, string timeString);
}

public class TimezoneSessionService : ITimezoneSessionService
{
    private readonly ILogger<TimezoneSessionService> _logger;
    private string? _timezoneName;
    private int? _timezoneOffsetMinutes;

    public TimezoneSessionService(ILogger<TimezoneSessionService> logger)
    {
        _logger = logger;
    }

    public string? TimezoneName => _timezoneName;
    public int? TimezoneOffsetMinutes => _timezoneOffsetMinutes;
    public bool IsTimezoneDetected => _timezoneName != null && _timezoneOffsetMinutes.HasValue;
    public bool IsUsingAestFallback => !IsTimezoneDetected;

    public void SetTimezone(string timezoneName, int offsetMinutes)
    {
        _timezoneName = timezoneName;
        _timezoneOffsetMinutes = offsetMinutes;
        _logger.LogInformation("Timezone detected: {TimezoneName} with offset {OffsetMinutes} minutes", 
            timezoneName, offsetMinutes);
    }

    public DateTime ConvertUtcToUserLocal(DateTime utcDateTime)
    {
        // The returned DateTime is tagged Kind=Local. Without this tag, callers
        // that re-check `value.Kind == Utc` (e.g. TimelineGrouping.PctOfDay) end
        // up converting twice — a sleep block from 22:00 to 06:00 then renders
        // shifted +10h on an AEST host, stretching across two-thirds of the
        // day strip instead of one-quarter. AddHours/AddMinutes preserve Kind,
        // so we have to SpecifyKind explicitly.
        if (!IsTimezoneDetected)
        {
            _logger.LogDebug("Timezone not detected, using AEST fallback (UTC+10)");
            // AEST fallback: UTC+10 (no daylight saving)
            return DateTime.SpecifyKind(utcDateTime.AddHours(10), DateTimeKind.Local);
        }

        // Convert UTC to user's timezone using the offset.
        // Note: JavaScript getTimezoneOffset() returns positive values for timezones behind UTC,
        // so we subtract the offset to get the local time.
        var userLocalTime = DateTime.SpecifyKind(
            utcDateTime.AddMinutes(-_timezoneOffsetMinutes!.Value),
            DateTimeKind.Local);
        _logger.LogDebug("Converted UTC {UtcTime} to user local {LocalTime} using offset {Offset}",
            utcDateTime, userLocalTime, _timezoneOffsetMinutes);
        return userLocalTime;
    }

    public DateTime ConvertUserLocalToUtc(DateTime localDateTime)
    {
        if (!IsTimezoneDetected)
        {
            _logger.LogDebug("Timezone not detected, using AEST fallback (UTC+10)");
            // AEST fallback: UTC+10 (no daylight saving)
            // For AEST, we SUBTRACT 10 hours from local time to get UTC
            var aestUtcTime = localDateTime.AddHours(-10);
            return DateTime.SpecifyKind(aestUtcTime, DateTimeKind.Utc);
        }

        // Convert user's local time to UTC using the offset
        // Add the offset to get UTC time
        var utcTime = localDateTime.AddMinutes(_timezoneOffsetMinutes!.Value);
        var result = DateTime.SpecifyKind(utcTime, DateTimeKind.Utc);
        _logger.LogDebug("Converted user local {LocalTime} to UTC {UtcTime} using offset {Offset}", 
            localDateTime, result, _timezoneOffsetMinutes);
        return result;
    }

    public string FormatUtcForUserDisplay(DateTime utcDateTime)
    {
        var userLocalTime = ConvertUtcToUserLocal(utcDateTime);
        return userLocalTime.ToString("dd/MM/yy HH:mm");
    }

    public (string date, string time) ConvertUtcToSeparateUserLocal(DateTime utcDateTime)
    {
        var userLocalTime = ConvertUtcToUserLocal(utcDateTime);
        var date = userLocalTime.ToString("yyyy-MM-dd");
        var time = userLocalTime.ToString("HH:mm");
        return (date, time);
    }

    public DateTime ConvertSeparateUserLocalToUtc(string dateString, string timeString)
    {
        try
        {
            if (DateTime.TryParse($"{dateString}T{timeString}", out var localDateTime))
            {
                return ConvertUserLocalToUtc(localDateTime);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse date/time: {Date} {Time}", dateString, timeString);
        }

        // Fallback to current UTC time
        _logger.LogWarning("Using current UTC time as fallback for date: {Date}, time: {Time}", dateString, timeString);
        return DateTime.UtcNow;
    }
}