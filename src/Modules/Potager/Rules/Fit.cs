namespace Potager.Rules;

/// <summary>How many plants go in a space, by how far apart they're set. Whatever someone says instead is right.</summary>
public static class Fit
{
    /// <param name="spacing">Centimetres apart. Null when nobody knows, and then neither does this.</param>
    /// <param name="rowSpacing">Between rows. As far as between plants when it isn't known.</param>
    public static int? Count(int width, int length, bool round, bool rows, int? spacing, int? rowSpacing)
    {
        if (spacing is not > 0 || width <= 0 || length <= 0) return null;
        double s = spacing.Value, r = rowSpacing is > 0 ? rowSpacing.Value : s;
        if (round) return Math.Max(1, (int)Math.Floor(Math.PI * width * width / 4 / (s * s)));
        static int Along(int cm, double apart) => Math.Max(1, (int)Math.Floor(cm / apart));
        // Rows run the long way.
        return rows ? Along(Math.Min(width, length), r) * Along(Math.Max(width, length), s) : Along(width, s) * Along(length, s);
    }
}
