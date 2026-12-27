using System.ComponentModel.DataAnnotations;

namespace Feeding.Models.Measurements;

/// <summary>
/// Temperature measurement with all related details (Australian medical standards - Celsius only)
/// </summary>
public class TemperatureMeasurement : BaseMeasurement
{
    public TemperatureMeasurement()
    {
        MeasurementType = "Temperature";
    }
    
    /// <summary>
    /// Temperature value in Celsius (Australian medical standard)
    /// </summary>
    [Required]
    [Range(30.0, 45.0, ErrorMessage = "Temperature must be between 30°C and 45°C")]
    public decimal TemperatureCelsius { get; set; }
    
    /// <summary>
    /// Method used to take the temperature
    /// </summary>
    [Required]
    public TemperatureMethod Method { get; set; }
    
    /// <summary>
    /// Specific location on body where temperature was taken
    /// </summary>
    public string? BodyLocation { get; set; }
    
    /// <summary>
    /// Room temperature at time of measurement (Celsius)
    /// </summary>
    public decimal? RoomTemperature { get; set; }
    
    /// <summary>
    /// Description of clothing baby was wearing
    /// </summary>
    public string? Clothing { get; set; }
    
    public override string GetDisplayValue()
    {
        return $"{TemperatureCelsius:F3}°C";
    }
    
    public override string GetUnit()
    {
        return "°C";
    }
    
    public override MeasurementStatus GetStatus()
    {
        return TemperatureCelsius switch
        {
            < 36.1m => MeasurementStatus.Low,
            > 37.2m when TemperatureCelsius <= 38.0m => MeasurementStatus.High,
            > 38.0m => MeasurementStatus.Critical,
            _ => MeasurementStatus.Normal
        };
    }
    
    /// <summary>
    /// Gets the CSS class for color coding based on temperature status
    /// </summary>
    public string GetStatusCssClass()
    {
        return GetStatus() switch
        {
            MeasurementStatus.Low => "text-info fw-bold",      // Blue for low
            MeasurementStatus.High => "text-warning fw-bold",  // Orange for high
            MeasurementStatus.Critical => "text-danger fw-bold", // Red for critical
            _ => "text-success fw-bold"                         // Green for normal
        };
    }
    
    /// <summary>
    /// Gets the background CSS class for badges
    /// </summary>
    public string GetStatusBadgeClass()
    {
        return GetStatus() switch
        {
            MeasurementStatus.Low => "bg-info",
            MeasurementStatus.High => "bg-warning",
            MeasurementStatus.Critical => "bg-danger",
            _ => "bg-success"
        };
    }
    
    /// <summary>
    /// Gets the status description for display
    /// </summary>
    public string GetStatusDescription()
    {
        return GetStatus() switch
        {
            MeasurementStatus.Low => "Low temperature",
            MeasurementStatus.High => "Elevated temperature", 
            MeasurementStatus.Critical => "High fever",
            _ => "Normal temperature"
        };
    }
}

/// <summary>
/// Methods for taking temperature measurements
/// </summary>
public enum TemperatureMethod
{
    [Display(Name = "Oral")]
    Oral,
    
    [Display(Name = "Rectal")]
    Rectal,
    
    [Display(Name = "Axillary (Armpit)")]
    Axillary,
    
    [Display(Name = "Temporal (Forehead)")]
    Temporal,
    
    [Display(Name = "Ear (Tympanic)")]
    Ear,
    
    [Display(Name = "Non-contact Infrared")]
    NonContactInfrared
}