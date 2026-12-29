using System.ComponentModel.DataAnnotations;

namespace Feeding.Models;

public class SleepSession : IMadeOnce, IOfABaby
{
    public int Id { get; set; }
    public int BabyId { get; set; }
    
    [Required]
    public DateTime StartTime { get; set; }
    
    public DateTime? EndTime { get; set; }
    
    /// <summary>
    /// Duration in minutes. Stored explicitly for performance in analytics queries.
    /// </summary>
    public int? DurationMinutes { get; set; }
    
    /// <inheritdoc cref="IMadeOnce.ClientId"/>
    public Guid? ClientId { get; set; }

    // Audit fields
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }
    
    /// <summary>
    /// Determines if the sleep session is currently ongoing (no end time).
    /// </summary>
    public bool IsOngoing => EndTime == null;
    
    /// <summary>
    /// Calculates duration based on StartTime and EndTime.
    /// </summary>
    public TimeSpan? GetDuration()
    {
        if (EndTime == null)
            return null;
            
        return EndTime.Value - StartTime;
    }
}
