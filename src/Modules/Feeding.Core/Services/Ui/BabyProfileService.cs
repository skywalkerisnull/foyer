using Feeding.Data;
using Feeding.Models;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services.Ui;

/// <summary>
/// Who the child is whom this work is about (<see cref="WhoseRecords"/>): name, birth and notes, from their row in <c>Babies</c>.
/// </summary>
public class BabyProfileService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly Feeding.Services.IRealTimeService? _realTime;

    public BabyProfileService(
        IDbContextFactory<FeedingContext> contextFactory,
        Feeding.Services.IRealTimeService? realTime = null)
    {
        _contextFactory = contextFactory;
        _realTime = realTime;
    }

    public async Task<BabyProfileData> GetAsync()
    {
        using var context = _contextFactory.CreateDbContext();
        var baby = await Children.This(context).AsNoTracking().SingleAsync();
        // Never filled in: as before there was anything saved.
        return baby is { UpdatedAt: null, Name: "" } ? Defaults() : new()
        {
            Name = baby.Name, Initial = baby.Name.Length > 0 ? new System.Globalization.StringInfo(baby.Name).SubstringByTextElements(0, 1).ToUpperInvariant() : "",
            DateOfBirth = baby.BirthDate, BirthWeightGrams = baby.BirthWeightGrams, BirthHeightCm = baby.BirthLengthCm, Sex = baby.Sex, Notes = baby.Notes,
        };
    }

    public async Task SaveAsync(BabyProfileData data)
    {
        using var context = _contextFactory.CreateDbContext();
        var baby = await Children.This(context).SingleAsync();
        (baby.Name, baby.BirthDate, baby.BirthWeightGrams, baby.BirthLengthCm, baby.Sex, baby.Notes, baby.UpdatedAt) =
            (data.Name ?? "", data.DateOfBirth, data.BirthWeightGrams, data.BirthHeightCm, data.Sex ?? "unspecified", data.Notes ?? "", DateTime.UtcNow);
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
        Name = "Baby",
        Initial = "B",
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
