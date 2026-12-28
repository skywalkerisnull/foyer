namespace Potager.Rules;

/// <summary>Something on the map: its centre, its size before it's turned, and how far it's turned.</summary>
public readonly record struct Rect(int X, int Y, int Width, int Length, int Turn);

/// <summary>The garden from above, in whole centimetres: x across and y down from its top left corner, turned clockwise about the centre. assets/map.js does the same to what's dragged.</summary>
public static class MapGeometry
{
    public const int Step = 5, TurnStep = 15, LeastGarden = 100, MostGarden = 20_000, LeastBed = 10, MostBed = 5_000;

    public static int Snap(double cm) => (int)Math.Round(cm / Step, MidpointRounding.AwayFromZero) * Step;
    public static int SnapTurn(double degrees) => (((int)Math.Round(degrees / TurnStep, MidpointRounding.AwayFromZero) * TurnStep) % 360 + 360) % 360;

    /// <summary>On to the next five centimetres, that way.</summary>
    public static int Nudge(int cm, int way) => way > 0 ? (int)Math.Floor(cm / (double)Step + 1) * Step : (int)Math.Ceiling(cm / (double)Step - 1) * Step;

    public static bool Inside(int x, int y, int gardenWidth, int gardenLength) => x >= 0 && y >= 0 && x <= gardenWidth && y <= gardenLength;
    public static (int X, int Y) Keep(int x, int y, int gardenWidth, int gardenLength) => (Math.Clamp(x, 0, gardenWidth), Math.Clamp(y, 0, gardenLength));

    /// <summary>From its own top left, clockwise.</summary>
    public static IReadOnlyList<(double X, double Y)> Corners(double x, double y, double width, double length, int turn)
    {
        var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
        (double X, double Y) At(double across, double down) => (x + across * cos - down * sin, y + across * sin + down * cos);
        return [At(-width / 2, -length / 2), At(width / 2, -length / 2), At(width / 2, length / 2), At(-width / 2, length / 2)];
    }

    /// <summary>All of it is in the garden.</summary>
    public static bool Within(Rect bed, int gardenWidth, int gardenLength) => Corners(bed).All(c => c.X >= -0.01 && c.Y >= -0.01 && c.X <= gardenWidth + 0.01 && c.Y <= gardenLength + 0.01);

    /// <summary>Whether one lies over any of the other. Side by side isn't over, and neither is the centimetre lost by rounding. A round one counts as its square.</summary>
    public static bool Overlap(Rect a, Rect b)
    {
        var (one, two) = (Corners(a), Corners(b));
        return new[] { a.Turn, a.Turn + 90, b.Turn, b.Turn + 90 }.All(turn =>
        {
            var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
            double Along((double X, double Y) c) => c.X * cos + c.Y * sin;
            return one.Max(Along) > two.Min(Along) + 1 && two.Max(Along) > one.Min(Along) + 1;
        });
    }

    private static IReadOnlyList<(double X, double Y)> Corners(Rect r) => Corners(r.X, r.Y, r.Width, r.Length, r.Turn);

    /// <summary>How much of the map it takes up across and down, once it's turned.</summary>
    public static (double Width, double Length) Extent(double width, double length, int turn)
    {
        var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
        return (Math.Abs(width * cos) + Math.Abs(length * sin), Math.Abs(width * sin) + Math.Abs(length * cos));
    }
}
