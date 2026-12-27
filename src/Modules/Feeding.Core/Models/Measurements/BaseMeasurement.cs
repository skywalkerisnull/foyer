using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Feeding.Models.Measurements;

/// <summary>
/// Base class for all types of measurements that can be taken for a baby
/// </summary>
public abstract class BaseMeasurement : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }

    /// <inheritdoc cref="IMadeOnce.ClientId"/>
    public Guid? ClientId { get; set; }
    
    [Required]
    public DateTime DateTime { get; set; } = DateTime.UtcNow;
    
    /// <summary>
    /// The type of measurement (Temperature, Weight, Height, etc.)
    /// </summary>
    [Required]
    public string MeasurementType { get; set; } = string.Empty;
    
    /// <summary>
    /// Optional reference to a feeding entry if this measurement was taken during feeding
    /// </summary>
    public int? FeedingEntryId { get; set; }
    public FeedingEntry? FeedingEntry { get; set; }
    
    /// <summary>
    /// General notes about this measurement
    /// </summary>
    public string? Notes { get; set; }
    
    /// <summary>
    /// Additional metadata stored as JSON for extensibility
    /// </summary>
    public string? Metadata { get; set; }
    
    // Audit fields
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }
    
    /// <summary>
    /// Gets the display value for this measurement
    /// </summary>
    public abstract string GetDisplayValue();
    
    /// <summary>
    /// Gets the unit of measurement
    /// </summary>
    public abstract string GetUnit();
    
    /// <summary>
    /// Gets the severity/status of this measurement (Normal, Warning, Critical)
    /// </summary>
    public abstract MeasurementStatus GetStatus();
    
    /// <summary>
    /// Gets additional typed metadata
    /// </summary>
    protected T? GetMetadata<T>() where T : class
    {
        if (string.IsNullOrEmpty(Metadata)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(Metadata);
        }
        catch
        {
            return null;
        }
    }
    
    /// <summary>
    /// Sets additional typed metadata
    /// </summary>
    protected void SetMetadata<T>(T data) where T : class
    {
        Metadata = JsonSerializer.Serialize(data);
    }
}

/// <summary>
/// Status levels for measurements
/// </summary>
public enum MeasurementStatus
{
    Normal,
    Low,
    High,
    Critical
}