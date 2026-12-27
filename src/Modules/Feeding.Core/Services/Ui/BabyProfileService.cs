using System.Text.Json;
using Feeding.Data;
using Feeding.Helpers;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Feeding.Services.Ui;

/// <summary>
/// Scoped service for runtime-mutable baby identity (name, initial, age,
/// stats). Wraps an <c>AppSettings</c> row keyed <c>"BabyProfile"</c> with
/// JSON-serialised <see cref="BabyProfileData"/>. Defaults to the constants
/// in <see cref="BabyProfile"/> until a user saves an edit from ProfileScreen.
///
/// Wave 6 will rewire the shell (TopBar, DesktopSidebar) to consume this
/// service. For now only ProfileScreen reads/writes through it — the rest of
/// the UI continues to read the static <see cref="BabyProfile"/> constants.
/// </summary>
public class BabyProfileService
{
    private const string SettingsKey = "BabyProfile";

    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly Feeding.Services.IRealTimeService? _realTime;
    private readonly ILogger<BabyProfileService> _logger;

    public BabyProfileService(
        IDbContextFactory<FeedingContext> contextFactory,
        ILogger<BabyProfileService> logger,
        Feeding.Services.IRealTimeService? realTime = null)
    {
        _contextFactory = contextFactory;
        _logger = logger;
        _realTime = realTime;
    }

    /// <summary>
    /// Load the baby profile. Falls back to the constants in
    /// <see cref="BabyProfile"/> if no row is stored.
    /// </summary>
    public async Task<BabyProfileData> GetAsync()
    {
        using var context = _contextFactory.CreateDbContext();

        var json = await context.AppSettings
            .Where(s => s.Key == SettingsKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();

        if (string.IsNullOrEmpty(json))
        {
            return Defaults();
        }

        try
        {
            return JsonSerializer.Deserialize<BabyProfileData>(json) ?? Defaults();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize baby profile, returning defaults");
            return Defaults();
        }
    }

    public async Task SaveAsync(BabyProfileData data)
    {
        using var context = _contextFactory.CreateDbContext();
        var json = JsonSerializer.Serialize(data);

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

        // Push to every connected circuit so TopBar / DesktopSidebar pick up
        // the new name/DOB without waiting for a page navigation. Optional so
        // the service stays usable in tests that don't wire IRealTimeService.
        if (_realTime is not null)
        {
            await _realTime.NotifyDataChanged();
        }
    }

    private static BabyProfileData Defaults() => new()
    {
        Name = BabyProfile.Name,
        Initial = BabyProfile.Initial,
        // Deprecated free-text fields, kept for backwards compatibility with
        // anything still reading them; new code derives stats from real
        // measurements / DOB. Stop populating them with the static defaults
        // so legacy display paths fall back gracefully to "—".
        Age = string.Empty,
        Weight = string.Empty,
        Height = string.Empty,
        Temp = string.Empty,
    };
}

/// <summary>
/// Runtime baby profile model. Identity (Name/Initial) + persistent birth
/// data (DOB, birth weight/height, sex, notes). Current weight/height/temp
/// are NOT stored here — ProfileScreen pulls the latest from
/// <see cref="MeasurementService"/> so editing this page never goes out of
/// sync with a logged measurement.
/// </summary>
public class BabyProfileData
{
    public string Name { get; set; } = string.Empty;
    public string Initial { get; set; } = string.Empty;

    /// <summary>Date of birth — drives the computed age display.</summary>
    public DateOnly? DateOfBirth { get; set; }
    /// <summary>Birth weight in grams.</summary>
    public decimal? BirthWeightGrams { get; set; }
    /// <summary>Birth length in centimetres.</summary>
    public decimal? BirthHeightCm { get; set; }
    /// <summary>"male" / "female" / "other" / "unspecified" (default).
    /// Drives WHO/CDC percentile chart selection.</summary>
    public string Sex { get; set; } = "unspecified";
    /// <summary>Free-text allergies / conditions / caregiver notes.</summary>
    public string Notes { get; set; } = string.Empty;

    // ── Deprecated — superseded by DOB + live measurement lookups.
    //    Kept on the serialised shape so older JSON blobs deserialise
    //    cleanly; ignored by the new ProfileScreen rendering path.
    public string Age { get; set; } = string.Empty;
    public string Weight { get; set; } = string.Empty;
    public string Height { get; set; } = string.Empty;
    public string Temp { get; set; } = string.Empty;
}
