namespace Potager.Rules;

/// <summary>Something climbable on the map, from one end to the other. Its ends are the same when nobody has said how long it is.</summary>
public readonly record struct Line(double X1, double Y1, double X2, double Y2)
{
    public double Length => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
}

/// <summary>Where shade falls at midday, when the sun is due north or due south, in the map's centimetres: x across and y down. A guide for the longest part of the day, and nothing of the mornings and evenings.</summary>
/// <param name="AcrossCm">From the line to where its shadow ends.</param>
public readonly record struct Shadow(double AcrossCm, double DownCm)
{
    public double Length => Math.Sqrt(AcrossCm * AcrossCm + DownCm * DownCm);
}

public static class Shade
{
    private const double Tilt = 23.44;

    /// <summary>A sun this low throws a shadow that means nothing in a garden.</summary>
    private const double Longest = 10;

    /// <summary>How far across a teepee, or anything whose length nobody has said, is taken to be.</summary>
    private const double Narrow = 50;

    /// <summary>How far north of the equator the sun is overhead that day, in degrees.</summary>
    public static double Declination(DateOnly day) => -Tilt * Math.Cos(2 * Math.PI * (day.DayOfYear + 10) / 365);

    /// <summary>The shortest day where home is.</summary>
    public static DateOnly Midwinter(double latitude, int year) => latitude < 0 ? new(year, 6, 21) : new(year, 12, 21);

    /// <summary>How far south a shadow reaches for each centimetre of height. Below zero, it falls north.</summary>
    public static double South(double latitude, DateOnly day)
    {
        var low = Declination(day) - latitude;
        return Math.Abs(low) >= 85 ? Longest * Math.Sign(low) : Math.Clamp(Math.Tan(low * Math.PI / 180), -Longest, Longest);
    }

    /// <param name="north">The compass bearing of the map's top.</param>
    public static Shadow Of(double height, double latitude, DateOnly day, int north)
    {
        var (sin, cos) = Math.SinCos(north * Math.PI / 180);
        var reach = height * South(latitude, day);
        return new(reach * sin, reach * cos);
    }

    /// <summary>How tall it is that day: nothing before it's in the ground, then evenly up to all of it when it's ready. A guess at the way between, and all of it when nobody knows how long it takes.</summary>
    public static int Grown(int full, DateOnly planted, DateOnly? ready, DateOnly day) =>
        day < planted ? 0 : ready is { } by && by > day ? (int)Math.Round(full * (double)(day.DayNumber - planted.DayNumber) / (by.DayNumber - planted.DayNumber)) : full;

    /// <summary>What throws a shadow, and how high: the whole of it when it's solid, else as high as what's growing up it.</summary>
    /// <param name="climbers">How tall each is.</param>
    public static int Height(int support, bool solid, IEnumerable<int> climbers) => solid ? support : climbers.Select(c => Math.Min(c, support)).DefaultIfEmpty(0).Max();

    /// <summary>What throws it, side on to the sun when nobody has said how long it is.</summary>
    public static Line Wide(Line line, Shadow shadow)
    {
        if (line.Length >= 1) return line;
        var (ax, ay) = (-shadow.DownCm / shadow.Length * Narrow / 2, shadow.AcrossCm / shadow.Length * Narrow / 2);
        return new(line.X1 - ax, line.Y1 - ay, line.X1 + ax, line.Y1 + ay);
    }

    /// <summary>Whether a spot is in it.</summary>
    public static bool Holds(Line line, Shadow shadow, double x, double y)
    {
        if (shadow.Length < 1) return false;
        line = Wide(line, shadow);

        var (bx, by) = (line.X2 - line.X1, line.Y2 - line.Y1);
        var cross = bx * shadow.DownCm - by * shadow.AcrossCm;
        // End on to the sun, it shades a line.
        if (Math.Abs(cross) < line.Length * 1) return false;
        var (px, py) = (x - line.X1, y - line.Y1);
        var along = (px * shadow.DownCm - py * shadow.AcrossCm) / cross;
        var into = (bx * py - by * px) / cross;
        return along is >= 0 and <= 1 && into is > 0 and <= 1;
    }
}
