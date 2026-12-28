namespace Potager.Rules;

/// <summary>Part of a bed, in centimetres from its top left corner before it's turned.</summary>
public readonly record struct Plot(int X, int Y, int Width, int Length)
{
    public bool Holds(int x, int y) => x >= X && y >= Y && x <= X + Width && y <= Y + Length;
    public bool Overlaps(Plot other) => X < other.X + other.Width && other.X < X + Width && Y < other.Y + other.Length && other.Y < Y + Length;
}

/// <summary>What's left of a bed around what grows in it.</summary>
public static class ClearSpace
{
    public const string All = "all of it";
    private const int Most = 3;

    /// <summary>The largest first, up to three that don't overlap, none narrower than <paramref name="least"/>. Something with no place takes none: nobody knows where it is.</summary>
    /// <param name="round">All of a round one is one place, so whatever has a place in it has it all.</param>
    public static IReadOnlyList<Plot> In(int width, int length, bool round, IEnumerable<Plot> taken, int least = 20)
    {
        ArgumentNullException.ThrowIfNull(taken);
        Plot[] plots = [.. taken];
        if (width <= 0 || length <= 0) return [];
        if (plots.Length == 0) return [new(0, 0, width, length)];
        if (round) return [];
        // Fine enough for a box of 45 cm, and coarse enough that a bed of 50 m isn't a million squares.
        var cell = Math.Max(width, length) <= 1000 ? 5 : 10;
        var (across, down) = (Math.Max(1, width / cell), Math.Max(1, length / cell));
        // The last square goes to the edge, however wide the bed is.
        int X(int n) => n == across ? width : n * cell;
        int Y(int n) => n == down ? length : n * cell;
        var full = new bool[down, across];
        void Take(Plot p)
        {
            for (var y = 0; y < down; y++)
                for (var x = 0; x < across; x++) full[y, x] |= p.Overlaps(new(X(x), Y(y), X(x + 1) - X(x), Y(y + 1) - Y(y)));
        }

        foreach (var p in plots) Take(p);
        var found = new List<Plot>();
        while (found.Count < Most && Largest() is { } next)
        {
            found.Add(next);
            Take(next);
        }

        return found;

        Plot? Largest()
        {
            Plot? best = null;
            var heights = new int[across];
            for (var y = 0; y < down; y++)
            {
                for (var x = 0; x < across; x++) heights[x] = full[y, x] ? 0 : heights[x] + 1;
                for (var x = 0; x < across; x++)
                {
                    // As far as each run of columns goes at this one's height.
                    if (heights[x] == 0 || (x > 0 && heights[x - 1] == heights[x])) continue;
                    var (left, right) = (x, x);
                    while (left > 0 && heights[left - 1] >= heights[x]) left--;
                    while (right + 1 < across && heights[right + 1] >= heights[x]) right++;
                    var top = y + 1 - heights[x];
                    var plot = new Plot(X(left), Y(top), X(right + 1) - X(left), Y(y + 1) - Y(top));
                    if (Math.Min(plot.Width, plot.Length) >= least && (best is not { } b || (long)plot.Width * plot.Length > (long)b.Width * b.Length)) best = plot;
                }
            }

            return best;
        }
    }

    /// <summary>Where a place is in its bed: "north end", "south-west corner", "middle", or all of it.</summary>
    /// <param name="up">The compass bearing of the bed's own top edge, once it's turned. Null for one that isn't on the map: then it's as it's drawn.</param>
    public static string Where(Plot plot, int width, int length, int? up)
    {
        if (plot.Width >= width && plot.Length >= length) return All;
        int Side(double middle, int whole) => Math.Abs(middle / whole - 0.5) < 0.125 ? 0 : middle < whole / 2.0 ? -1 : 1;
        var (x, y) = (Side(plot.X + plot.Width / 2.0, width), Side(plot.Y + plot.Length / 2.0, length));
        if ((x, y) is (0, 0)) return "middle";
        var kind = x != 0 && y != 0 ? "corner" : "end";
        if (up is not { } bearing) return $"{string.Join(' ', ((string[])[y < 0 ? "top" : y > 0 ? "bottom" : "", x < 0 ? "left" : x > 0 ? "right" : ""]).Where(w => w.Length > 0))} {kind}";
        var degrees = Math.Atan2(x, -y) * 180 / Math.PI + bearing;
        return $"{Compass[(int)Math.Round(((degrees % 360) + 360) % 360 / 45, MidpointRounding.AwayFromZero) % 8]} {kind}";
    }

    private static readonly string[] Compass = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
}
