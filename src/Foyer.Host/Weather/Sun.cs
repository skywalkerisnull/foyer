namespace Foyer.Host.Weather;

/// <summary>Sunrise and sunset, by the US National Oceanic and Atmospheric Administration's equations (https://gml.noaa.gov/grad/solcalc/solareqns.PDF). A place to a tenth of a degree is out by half a minute at most.</summary>
internal static class Sun
{
    /// <summary>For the day as it's reckoned near that longitude, in UTC. Null where the sun doesn't rise or doesn't set.</summary>
    public static (DateTimeOffset Rises, DateTimeOffset Sets)? On(DateOnly day, double latitude, double longitude)
    {
        // The year as an angle, at the middle of the day there.
        var year = 2 * Math.PI / (DateTime.IsLeapYear(day.Year) ? 366 : 365) * (day.DayOfYear - 1 - longitude / 360);
        var equation = 229.18 * (0.000075 + 0.001868 * Math.Cos(year) - 0.032077 * Math.Sin(year) - 0.014615 * Math.Cos(2 * year) - 0.040849 * Math.Sin(2 * year));
        var tilt = 0.006918 - 0.399912 * Math.Cos(year) + 0.070257 * Math.Sin(year) - 0.006758 * Math.Cos(2 * year) + 0.000907 * Math.Sin(2 * year) - 0.002697 * Math.Cos(3 * year) + 0.00148 * Math.Sin(3 * year);
        var at = double.DegreesToRadians(latitude);
        // 90.833 degrees from overhead: its edge on the horizon, lifted by the air.
        var turn = double.RadiansToDegrees(Math.Acos(Math.Cos(double.DegreesToRadians(90.833)) / (Math.Cos(at) * Math.Cos(tilt)) - Math.Tan(at) * Math.Tan(tilt)));
        if (double.IsNaN(turn)) return null;
        var midnight = new DateTimeOffset(day, TimeOnly.MinValue, TimeSpan.Zero);
        return (midnight.AddMinutes(720 - 4 * (longitude + turn) - equation), midnight.AddMinutes(720 - 4 * (longitude - turn) - equation));
    }
}
