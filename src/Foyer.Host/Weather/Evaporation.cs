namespace Foyer.Host.Weather;

/// <summary>
/// Reference evapotranspiration from a day's temperatures alone, for when there's nothing better: FAO Irrigation and Drainage Paper 56, equation 52 (Hargreaves), with the sun's strength at the top of the
/// air from its equations 21 to 25 (https://www.fao.org/4/x0490e/x0490e07.htm). It says itself that it's too low where it's windy and too high where it's humid.
/// </summary>
internal static class Evaporation
{
    /// <summary>In mm a day. Null when the temperatures can't be a day's.</summary>
    public static decimal? Rough(DateOnly day, double latitude, decimal? min, decimal? max) => min is { } low && max is { } high && high >= low
        ? Math.Round((decimal)Math.Max(0, 0.0023 * ((double)(low + high) / 2 + 17.8) * Math.Sqrt((double)(high - low)) * AboveTheAir(day, latitude)), 2) : null;

    /// <summary>The sun's radiation above the air, as the mm of water a day it would dry up.</summary>
    internal static double AboveTheAir(DateOnly day, double latitude)
    {
        var (at, year) = (latitude * Math.PI / 180, 2 * Math.PI * day.DayOfYear / 365);
        var (near, tilt) = (1 + (0.033 * Math.Cos(year)), 0.409 * Math.Sin(year - 1.39));
        var sunset = Math.Acos(Math.Clamp(-Math.Tan(at) * Math.Tan(tilt), -1, 1));
        return 0.408 * (24 * 60 / Math.PI) * 0.0820 * near * ((sunset * Math.Sin(at) * Math.Sin(tilt)) + (Math.Cos(at) * Math.Cos(tilt) * Math.Sin(sunset)));
    }
}
