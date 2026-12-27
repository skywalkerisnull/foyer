using System.ComponentModel.DataAnnotations;

namespace Feeding.Models;

public class PumpSession
{
    public int Id { get; set; }
    
    [Required]
    public DateTime StartTime { get; set; } = DateTime.UtcNow;
    
    public DateTime? EndTime { get; set; }
    
    // Total duration in minutes
    public int? TotalDurationMinutes { get; set; }
    
    // Milk collected per breast (in mL)
    public decimal? LeftBreastVolume { get; set; }
    public decimal? RightBreastVolume { get; set; }
    
    // Session segments for pauses/resumes and breast switching
    public List<PumpSessionSegment> Segments { get; set; } = new();
    
    // Current status
    public PumpSessionStatus Status { get; set; } = PumpSessionStatus.Active;
    
    // Notes or comments
    public string? Notes { get; set; }
    
    // Audit fields
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}

public class PumpSessionSegment
{
    public int Id { get; set; }
    public int PumpSessionId { get; set; }
    public PumpSession PumpSession { get; set; } = null!;
    
    [Required]
    public DateTime StartTime { get; set; }
    
    public DateTime? EndTime { get; set; }
    
    // Which breast was being pumped
    public PumpBreast Breast { get; set; }
    
    // Duration in minutes
    public int? DurationMinutes { get; set; }
}

public enum PumpSessionStatus
{
    Active,
    Paused,
    Completed,
    Cancelled
}

public enum PumpBreast
{
    Left,
    Right,
    Both
}