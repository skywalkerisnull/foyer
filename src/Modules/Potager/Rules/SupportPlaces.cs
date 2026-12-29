namespace Potager.Rules;

/// <summary>Which of a bed's own sides something stands along, before it's turned. Kept as this, so it moves, turns and grows with the bed.</summary>
public enum Side { None, Top, Right, Bottom, Left, Middle }

/// <summary>Where a trellis is, from what someone said of it.</summary>
public static class SupportPlaces
{
    /// <summary>The compass point, 0 north to 3 west, that a side of a bed faces.</summary>
    /// <param name="up">The bearing the bed's top faces.</param>
    public static int Faces(Side side, int up) => (int)Math.Round((up + 90 * ((int)side - 1)) / 90.0, MidpointRounding.AwayFromZero) % 4;

    /// <summary>The side that faces that way. Every way has one.</summary>
    public static Side Facing(int compass, int up) => ((Side[])[Side.Top, Side.Right, Side.Bottom, Side.Left]).First(s => Faces(s, up) == compass);

    /// <summary>Its ends on the map. Down the middle of a bed is its long way; in a round one it's a point.</summary>
    public static Line On(Rect bed, bool round, Side side)
    {
        if (round) return new(bed.X, bed.Y, bed.X, bed.Y);
        var c = MapGeometry.Corners(bed.X, bed.Y, bed.Width, bed.Length, bed.Turn);
        if (side != Side.Middle)
        {
            var at = (int)side - 1;
            var (a, b) = (c[at], c[(at + 1) % 4]);
            return new(a.X, a.Y, b.X, b.Y);
        }

        (double X, double Y) Half(int one, int two) => ((c[one].X + c[two].X) / 2, (c[one].Y + c[two].Y) / 2);
        var (from, to) = bed.Width >= bed.Length ? (Half(3, 0), Half(1, 2)) : (Half(0, 1), Half(2, 3));
        return new(from.X, from.Y, to.X, to.Y);
    }
}
