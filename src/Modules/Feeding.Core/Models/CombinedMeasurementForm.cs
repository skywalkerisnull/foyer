using Feeding.Models.Measurements;

namespace Feeding.Models;

/// <summary>
/// Form model to hold combined weight and height measurement data for flexible entry
/// </summary>
public class CombinedMeasurementForm
{
    // Weight properties
    public bool IsClothed { get; set; }
    public string? ClothingDescription { get; set; }
    public WeightScaleType ScaleType { get; set; } = WeightScaleType.DigitalBaby;
    public decimal? ClothingWeightGrams { get; set; }
    
    // Height properties
    public decimal? HeightCentimetres { get; set; }
    public bool IsMeasuredLyingDown { get; set; } = true;
    public HeightMeasureMethod HeightMethod { get; set; } = HeightMeasureMethod.InfantMeasuringMat;
    public bool WasCooperative { get; set; }
    public int NumberOfMeasurements { get; set; } = 1;
    
    // Head circumference (optional)
    public decimal? HeadCircumferenceCm { get; set; }
    
    // Common properties
    public string? Notes { get; set; }
}