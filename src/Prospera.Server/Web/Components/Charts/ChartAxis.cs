using System.Globalization;

namespace Prospera.Server.Web.Components.Charts;

/// <summary>A money axis with round steps, and places on it. Amounts are cents; only positions on the page are fractions.</summary>
internal sealed record ChartAxis(long Min, long Max, long Step)
{
    private const int MostSteps = 5;
    private const long Dollar = 100;

    /// <summary>An axis that holds every amount from <paramref name="low"/> to <paramref name="high"/>.</summary>
    public static ChartAxis Of(long low, long high)
    {
        // Something to draw when every amount is the same.
        if (low == high) (low, high) = (low - 100 * Dollar, high + 100 * Dollar);
        for (var size = Dollar; ; size *= 10)
        {
            foreach (var step in (ReadOnlySpan<long>)[size, 2 * size, 5 * size])
            {
                var (first, last) = (FloorDiv(low, step), -FloorDiv(-high, step));
                if (last - first <= MostSteps) return new(first * step, last * step, step);
            }
        }
    }

    public IEnumerable<long> Ticks
    {
        get
        {
            for (var tick = Min; tick <= Max; tick += Step) yield return tick;
        }
    }

    /// <summary>How far down an amount is between <paramref name="top"/> and <paramref name="bottom"/>.</summary>
    public double Y(long cents, double top, double bottom) => top + (bottom - top) * ((double)(Max - cents) / (Max - Min));

    /// <summary>A tick's label, as exact as the step needs: <c>$450</c>, <c>$2.5k</c>, <c>$1.25m</c>.</summary>
    public string Label(long tick) => Short(tick, Step);

    /// <summary>An amount rounded to about three figures: <c>$684k</c>.</summary>
    public static string Rounded(long cents)
    {
        var size = Math.Abs(cents);
        var step = Dollar;
        while (size / step >= 1000) step *= 10;
        return Short((cents < 0 ? -1 : 1) * ((size + step / 2) / step * step), step);
    }

    private static string Short(long cents, long step)
    {
        var size = Math.Abs(cents);
        var (unit, name) = size >= 1_000_000 * Dollar ? (1_000_000 * Dollar, "m") : size >= 1000 * Dollar ? (1000 * Dollar, "k") : (Dollar, "");
        var decimals = 0;
        for (var place = unit; place > step && decimals < 3; place /= 10) decimals++;
        var part = decimals == 0 ? "" : "." + (size % unit * Power(decimals) / unit).ToString(CultureInfo.InvariantCulture).PadLeft(decimals, '0');
        return $"{(cents < 0 ? "\u2212" : "")}${size / unit}{(part.Length == 0 ? "" : part.TrimEnd('0').TrimEnd('.'))}{name}";
    }

    private static long Power(int places) => places switch { 1 => 10, 2 => 100, _ => 1000 };

    private static long FloorDiv(long value, long by) => value / by - (value % by < 0 ? 1 : 0);

    /// <summary>A position in an SVG attribute, whatever language the server runs in.</summary>
    public static string At(double position) => position.ToString("0.#", CultureInfo.InvariantCulture);
}
