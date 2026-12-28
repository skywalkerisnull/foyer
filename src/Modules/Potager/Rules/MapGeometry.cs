namespace Potager.Rules;

/// <summary>The garden from above, in whole centimetres: x across and y down from its top left corner, turned clockwise about the centre. assets/map.js does the same to what's dragged.</summary>
public static class MapGeometry
{
    public const int Step = 10, TurnStep = 15, LeastGarden = 100, MostGarden = 20_000, LeastBed = 10, MostBed = 5_000;

    public static int Snap(double cm) => (int)Math.Round(cm / Step, MidpointRounding.AwayFromZero) * Step;
    public static int SnapTurn(double degrees) => (((int)Math.Round(degrees / TurnStep, MidpointRounding.AwayFromZero) * TurnStep) % 360 + 360) % 360;

    /// <summary>On to the next ten centimetres, that way.</summary>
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

    /// <summary>How much of the map it takes up across and down, once it's turned.</summary>
    public static (double Width, double Length) Extent(double width, double length, int turn)
    {
        var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
        return (Math.Abs(width * cos) + Math.Abs(length * sin), Math.Abs(width * sin) + Math.Abs(length * cos));
    }
}
