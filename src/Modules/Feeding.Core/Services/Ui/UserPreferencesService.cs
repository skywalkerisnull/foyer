using System.Text.Json;
using Feeding.Data;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.Ui;

/// <summary>
/// Scoped service that persists per-user UI preferences (notification toggles,
/// units, temp scale, reminder hours, first-day-of-week) as a single JSON blob
/// in the <c>AppSettings</c> table under the key <c>"UserPreferences"</c>.
///
/// Surfaced from the v4 ProfileScreen so toggle changes survive page reloads.
/// Falls back to sensible defaults when no row exists, and logs (but swallows)
/// any deserialisation failure so a corrupted row never breaks the screen.
/// </summary>
public class UserPreferencesService
{
    private const string SettingsKey = "UserPreferences";

    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly ILogger<UserPreferencesService> _logger;

    public UserPreferencesService(
        IDbContextFactory<FeedingContext> contextFactory,
        ILogger<UserPreferencesService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <summary>
    /// Load user preferences. Returns a new <see cref="UserPreferences"/> with
    /// defaults if no row exists or the stored JSON is unreadable.
    /// </summary>
    public async Task<UserPreferences> GetAsync()
    {
        using var context = _contextFactory.CreateDbContext();

        var json = await context.AppSettings
            .Where(s => s.Key == SettingsKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();

        if (string.IsNullOrEmpty(json))
        {
            return new UserPreferences();
        }

        try
        {
            return JsonSerializer.Deserialize<UserPreferences>(json) ?? new UserPreferences();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize user preferences, returning defaults");
            return new UserPreferences();
        }
    }

    /// <summary>
    /// Save preferences as a JSON blob. Coerces non-metric values to safe
    /// defaults before persisting (e.g. <c>"F"</c> temperature scale silently
    /// becomes <c>"C"</c>) so the metric-only project standard is enforced
    /// even if a caller passes in stale state.
    /// </summary>
    public async Task SaveAsync(UserPreferences prefs)
    {
        // Defensive: never persist non-metric units / Fahrenheit.
        // The UI removes the option, but a hostile client could still send it.
        var safe = new UserPreferences
        {
            NotifMed = prefs.NotifMed,
            NotifFeed = prefs.NotifFeed,
            NotifVitD = prefs.NotifVitD,
            ReminderHours = prefs.ReminderHours <= 0 ? 3 : prefs.ReminderHours,
            Units = string.Equals(prefs.Units, "imperial", StringComparison.OrdinalIgnoreCase) ? "metric" : (prefs.Units ?? "metric"),
            TempScale = string.Equals(prefs.TempScale, "F", StringComparison.OrdinalIgnoreCase) ? "C" : (prefs.TempScale ?? "C"),
            FirstDayOfWeek = string.IsNullOrWhiteSpace(prefs.FirstDayOfWeek) ? "Monday" : prefs.FirstDayOfWeek,
        };

        using var context = _contextFactory.CreateDbContext();
        var json = JsonSerializer.Serialize(safe);

        var existing = await context.AppSettings
            .FirstOrDefaultAsync(s => s.Key == SettingsKey);

        if (existing != null)
        {
            existing.Value = json;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            context.AppSettings.Add(new AppSetting
            {
                Key = SettingsKey,
                Value = json,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
        }

        await context.SaveChangesAsync();
    }
}

/// <summary>
/// User-facing UI preferences persisted by <see cref="UserPreferencesService"/>.
/// </summary>
public class UserPreferences
{
    /// <summary>Notification: next-dose reminders for medications.</summary>
    public bool NotifMed { get; set; } = true;

    /// <summary>Notification: overdue feed alerts.</summary>
    public bool NotifFeed { get; set; } = false;

    /// <summary>Notification: daily Vitamin D reminder.</summary>
    public bool NotifVitD { get; set; } = true;

    /// <summary>Hours of inactivity before an overdue-feed alert fires.</summary>
    public int ReminderHours { get; set; } = 3;

    /// <summary>Unit system. Australia is metric-only; this is always "metric".</summary>
    public string Units { get; set; } = "metric";

    /// <summary>Temperature scale. Always "C" — metric-only standard.</summary>
    public string TempScale { get; set; } = "C";

    /// <summary>First day of the week label ("Monday", "Sunday", "Saturday").</summary>
    public string FirstDayOfWeek { get; set; } = "Monday";
}
