namespace Feeding.Models.Measurements;

/// <summary>What may be said of how something was measured, and the answer today's app fills in for each when nobody does.</summary>
public static class HowMeasured
{
    public const string Scale = "scale", Method = "method", Posture = "posture", Room = "room";
    public const WeightScaleType UsualScale = WeightScaleType.DigitalBaby;
    public const HeightMeasureMethod UsualMethod = HeightMeasureMethod.InfantMeasuringMat;
    public const decimal UsualRoom = 22m;
}
