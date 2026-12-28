namespace Feeding.Models.Measurements;

/// <summary>What may be said of how something was measured, and the answer today's app fills in for each when nobody does.</summary>
public static class HowMeasured
{
    public const string Scale = "scale", Method = "method", Posture = "posture", Room = "room";
    /// <summary>Of a temperature: that nobody said where it was taken. Its method, which has nothing for that, is then no answer.</summary>
    public const string NoSite = "nosite";
    public const WeightScaleType UsualScale = WeightScaleType.DigitalBaby;
    public const HeightMeasureMethod UsualMethod = HeightMeasureMethod.InfantMeasuringMat;
    public const decimal UsualRoom = 22m;
}
