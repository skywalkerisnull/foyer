using System.ComponentModel.DataAnnotations;

namespace Feeding.Models.Measurements;

/// <summary>
/// Weight measurement for tracking baby's growth (Australian medical standards - metric primary)
/// </summary>
public class WeightMeasurement : BaseMeasurement
{
    public WeightMeasurement()
    {
        MeasurementType = "Weight";
    }
    
    /// <summary>
    /// Weight in grams (primary unit for medical accuracy)
    /// </summary>
    [Required]
    [Range(500, 50000, ErrorMessage = "Weight must be between 500g and 50kg")]
    public decimal WeightGrams { get; set; }
    
    /// <summary>
    /// Whether baby was clothed during weighing
    /// </summary>
    public bool IsClothed { get; set; }
    
    /// <summary>
    /// Type of clothing if baby was clothed
    /// </summary>
    public string? ClothingDescription { get; set; }
    
    /// <summary>
    /// Scale type used for measurement
    /// </summary>
    public WeightScaleType ScaleType { get; set; } = WeightScaleType.DigitalBaby;
    
    /// <summary>
    /// Estimated weight of clothing/nappy in grams
    /// </summary>
    public decimal? ClothingWeightGrams { get; set; }
    
    /// <summary>
    /// Weight in kilograms (calculated, primary display unit)
    /// </summary>
    public decimal WeightKilograms => WeightGrams / 1000m;
    
    /// <summary>
    /// Net weight (excluding clothing) in grams
    /// </summary>
    public decimal NetWeightGrams => ClothingWeightGrams.HasValue && IsClothed 
        ? Math.Max(0, WeightGrams - ClothingWeightGrams.Value) 
        : WeightGrams;
    
    /// <summary>
    /// Net weight in kilograms
    /// </summary>
    public decimal NetWeightKilograms => NetWeightGrams / 1000m;
    
    public override string GetDisplayValue()
    {
        var net = NetWeightKilograms;
        return $"{net:F3}kg";
    }
    
    public override string GetUnit()
    {
        return "kg";
    }
    
    public override MeasurementStatus GetStatus()
    {
        // Basic status - in real implementation this would use WHO growth charts
        // and baby's age for proper percentile assessment
        var netKg = NetWeightKilograms;
        
        if (netKg < 2.5m) return MeasurementStatus.Low;    // Below typical birth weight
        if (netKg > 6.0m) return MeasurementStatus.High;   // Above 97th percentile for newborn
        return MeasurementStatus.Normal;
    }
    
    /// <summary>
    /// Gets weight difference from previous measurement
    /// </summary>
    public string GetWeightChangeDisplay(WeightMeasurement? previousWeight)
    {
        if (previousWeight == null) return "First measurement";
        
        var changeGrams = NetWeightGrams - previousWeight.NetWeightGrams;
        var changeKg = changeGrams / 1000m;
        
        var sign = changeKg >= 0 ? "+" : "";
        return $"{sign}{changeKg:F3}kg";
    }
}

/// <summary>
/// Height/Length measurement for tracking baby's growth (Australian medical standards)
/// </summary>
public class HeightMeasurement : BaseMeasurement
{
    public HeightMeasurement()
    {
        MeasurementType = "Height";
    }
    
    /// <summary>
    /// Height in centimetres (primary Australian medical unit)
    /// </summary>
    [Required]
    [Range(30, 120, ErrorMessage = "Height must be between 30cm and 120cm")]
    public decimal HeightCentimetres { get; set; }
    
    /// <summary>
    /// Whether this was measured lying down (length) or standing (height)
    /// </summary>
    public bool IsMeasuredLyingDown { get; set; } = true; // Default for babies
    
    /// <summary>
    /// Method used to measure height/length
    /// </summary>
    public HeightMeasureMethod Method { get; set; } = HeightMeasureMethod.InfantMeasuringMat;
    
    /// <summary>
    /// Whether baby was cooperative during measurement
    /// </summary>
    public bool WasCooperative { get; set; }
    
    /// <summary>
    /// Number of measurements taken (for accuracy)
    /// </summary>
    public int NumberOfMeasurements { get; set; } = 1;
    
    /// <summary>
    /// Height in metres (for calculations)
    /// </summary>
    public decimal HeightMetres => HeightCentimetres / 100m;
    
    public override string GetDisplayValue()
    {
        return $"{HeightCentimetres:F1}cm";
    }
    
    public override string GetUnit()
    {
        return "cm";
    }
    
    public override MeasurementStatus GetStatus()
    {
        // Basic status - in real implementation this would use WHO growth charts
        // and baby's age for proper percentile assessment
        if (HeightCentimetres < 45) return MeasurementStatus.Low;    // Below typical birth length
        if (HeightCentimetres > 65) return MeasurementStatus.High;   // Above 97th percentile for newborn
        return MeasurementStatus.Normal;
    }
    
    /// <summary>
    /// Gets height difference from previous measurement
    /// </summary>
    public string GetHeightChangeDisplay(HeightMeasurement? previousHeight)
    {
        if (previousHeight == null) return "First measurement";
        
        var changeCm = HeightCentimetres - previousHeight.HeightCentimetres;
        var sign = changeCm >= 0 ? "+" : "";
        return $"{sign}{changeCm:F1}cm";
    }
    
    /// <summary>
    /// Gets measurement type description
    /// </summary>
    public string GetMeasurementTypeDescription()
    {
        return IsMeasuredLyingDown ? "Length (lying down)" : "Height (standing)";
    }
}

/// <summary>
/// Combined Weight and Height measurement (common in medical checkups)
/// </summary>
public class GrowthMeasurement : BaseMeasurement
{
    public GrowthMeasurement()
    {
        MeasurementType = "Growth";
    }
    
    /// <summary>
    /// Weight in grams
    /// </summary>
    [Required]
    [Range(500, 50000, ErrorMessage = "Weight must be between 500g and 50kg")]
    public decimal WeightGrams { get; set; }
    
    /// <summary>
    /// Height in centimetres
    /// </summary>
    [Required]
    [Range(30, 120, ErrorMessage = "Height must be between 30cm and 120cm")]
    public decimal HeightCentimetres { get; set; }
    
    /// <summary>
    /// Whether baby was clothed during weighing
    /// </summary>
    public bool IsClothed { get; set; }
    
    /// <summary>
    /// Whether height was measured lying down
    /// </summary>
    public bool IsMeasuredLyingDown { get; set; } = true;
    
    /// <summary>
    /// Scale type used
    /// </summary>
    public WeightScaleType ScaleType { get; set; } = WeightScaleType.DigitalBaby;
    
    /// <summary>
    /// Height measurement method
    /// </summary>
    public HeightMeasureMethod HeightMethod { get; set; } = HeightMeasureMethod.InfantMeasuringMat;
    
    /// <summary>
    /// Estimated clothing weight in grams
    /// </summary>
    public decimal? ClothingWeightGrams { get; set; }
    
    /// <summary>
    /// Head circumference in centimetres (optional)
    /// </summary>
    public decimal? HeadCircumferenceCm { get; set; }
    
    // Calculated properties
    public decimal WeightKilograms => WeightGrams / 1000m;
    public decimal NetWeightGrams => ClothingWeightGrams.HasValue && IsClothed 
        ? Math.Max(0, WeightGrams - ClothingWeightGrams.Value) 
        : WeightGrams;
    public decimal NetWeightKilograms => NetWeightGrams / 1000m;
    
    /// <summary>
    /// BMI calculation (weight in kg / height in metres squared)
    /// Note: BMI for infants is interpreted differently than adults
    /// </summary>
    public decimal BMI => NetWeightKilograms / ((HeightCentimetres / 100m) * (HeightCentimetres / 100m));
    
    public override string GetDisplayValue()
    {
        return $"{NetWeightKilograms:F3}kg, {HeightCentimetres:F1}cm";
    }
    
    public override string GetUnit()
    {
        return "kg/cm";
    }
    
    public override MeasurementStatus GetStatus()
    {
        // Combined assessment - would normally use WHO growth charts
        var weightStatus = GetWeightStatus();
        var heightStatus = GetHeightStatus();
        
        if (weightStatus == MeasurementStatus.Critical || heightStatus == MeasurementStatus.Critical)
            return MeasurementStatus.Critical;
        if (weightStatus == MeasurementStatus.High || heightStatus == MeasurementStatus.High)
            return MeasurementStatus.High;
        if (weightStatus == MeasurementStatus.Low || heightStatus == MeasurementStatus.Low)
            return MeasurementStatus.Low;
        
        return MeasurementStatus.Normal;
    }
    
    private MeasurementStatus GetWeightStatus()
    {
        var netKg = NetWeightKilograms;
        if (netKg < 2.5m) return MeasurementStatus.Low;
        if (netKg > 6.0m) return MeasurementStatus.High;
        return MeasurementStatus.Normal;
    }
    
    private MeasurementStatus GetHeightStatus()
    {
        if (HeightCentimetres < 45) return MeasurementStatus.Low;
        if (HeightCentimetres > 65) return MeasurementStatus.High;
        return MeasurementStatus.Normal;
    }
}

/// <summary>
/// Head circumference measurement. Split out from the legacy
/// <see cref="GrowthMeasurement"/> "combined checkup" type as part of the
/// single-source-of-truth migration: each kind of body measurement lives in
/// its own TPH subclass so the dashboard / profile screens only need to look
/// in one place for the latest reading.
/// </summary>
public class HeadCircumferenceMeasurement : BaseMeasurement
{
    public HeadCircumferenceMeasurement()
    {
        MeasurementType = "HeadCircumference";
    }

    /// <summary>Head circumference in centimetres.</summary>
    [Required]
    [Range(20, 60, ErrorMessage = "Head circumference must be between 20cm and 60cm")]
    public decimal HeadCircumferenceCm { get; set; }

    public override string GetDisplayValue() => $"{HeadCircumferenceCm:F1}cm";
    public override string GetUnit() => "cm";
    public override MeasurementStatus GetStatus()
    {
        // Newborn HC: ~32–37 cm. By 12m: ~44–47 cm. Treat anything outside
        // 30–55 as worth flagging; proper percentile work is a later WHO-chart
        // task. Kept loose so we don't false-alarm on typical infants.
        if (HeadCircumferenceCm < 30) return MeasurementStatus.Low;
        if (HeadCircumferenceCm > 55) return MeasurementStatus.High;
        return MeasurementStatus.Normal;
    }
}

/// <summary>
/// Sleep measurement for tracking sleep patterns
/// </summary>
public class SleepMeasurement : BaseMeasurement
{
    public SleepMeasurement()
    {
        MeasurementType = "Sleep";
    }
    
    /// <summary>
    /// Duration of sleep in minutes
    /// </summary>
    [Required]
    [Range(1, 1440, ErrorMessage = "Sleep duration must be between 1 minute and 24 hours")]
    public int DurationMinutes { get; set; }
    
    /// <summary>
    /// Quality of sleep
    /// </summary>
    public SleepQuality Quality { get; set; }
    
    /// <summary>
    /// Location where baby slept
    /// </summary>
    public string? SleepLocation { get; set; }
    
    /// <summary>
    /// Duration formatted as hours and minutes
    /// </summary>
    public string DurationFormatted
    {
        get
        {
            var hours = DurationMinutes / 60;
            var minutes = DurationMinutes % 60;
            return hours > 0 ? $"{hours}h {minutes}m" : $"{minutes}m";
        }
    }
    
    public override string GetDisplayValue()
    {
        return DurationFormatted;
    }
    
    public override string GetUnit()
    {
        return "duration";
    }
    
    public override MeasurementStatus GetStatus()
    {
        return Quality switch
        {
            SleepQuality.Poor => MeasurementStatus.Low,
            SleepQuality.Fair => MeasurementStatus.Normal,
            SleepQuality.Good => MeasurementStatus.Normal,
            SleepQuality.Excellent => MeasurementStatus.Normal,
            _ => MeasurementStatus.Normal
        };
    }
}

/// <summary>
/// Types of scales used for weighing
/// </summary>
public enum WeightScaleType
{
    [Display(Name = "Digital Baby Scale")]
    DigitalBaby,
    
    [Display(Name = "Mechanical Baby Scale")]
    MechanicalBaby,
    
    [Display(Name = "Hospital Grade Scale")]
    HospitalGrade,
    
    [Display(Name = "Home Digital Scale")]
    HomeDigital,
    
    [Display(Name = "Other")]
    Other
}

/// <summary>
/// Methods for measuring height/length
/// </summary>
public enum HeightMeasureMethod
{
    [Display(Name = "Infant Measuring Mat")]
    InfantMeasuringMat,
    
    [Display(Name = "Stadiometer (Standing)")]
    Stadiometer,
    
    [Display(Name = "Length Board")]
    LengthBoard,
    
    [Display(Name = "Measuring Tape")]
    MeasuringTape,
    
    [Display(Name = "Hospital Infantometer")]
    HospitalInfantometer,
    
    [Display(Name = "Other")]
    Other
}

public enum SleepQuality
{
    [Display(Name = "Poor")]
    Poor,
    
    [Display(Name = "Fair")]
    Fair,
    
    [Display(Name = "Good")]
    Good,
    
    [Display(Name = "Excellent")]
    Excellent
}