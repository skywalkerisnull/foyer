using System.Globalization;

namespace Prospera.Server.Web.Components.Charts;

/// <summary>A line or a set of columns.</summary>
/// <param name="Class">Its look in app.css: <c>s-base</c>, <c>s-p1</c> or <c>s-1</c> for a line; <c>fill-p1</c>, <c>col-in</c> or <c>col-out</c> for columns.</param>
/// <param name="Points">Oldest first.</param>
/// <param name="Group">For stacked columns, which of the columns beside each other this is a part of, such as "Money in".</param>
public sealed record ChartSeries(string Name, string Class, IReadOnlyList<(DateOnly Date, long Cents)> Points, string Group = "")
{
    /// <summary>Up to this date it only follows another line, so the tooltip leaves it out there.</summary>
    public DateOnly? FollowsUntil { get; init; }

    /// <summary>What a line that becomes a forecast is called up to then, such as "Saved".</summary>
    public string? Past { get; init; }

    /// <summary>What comes before the points that are drawn, for the window under the chart to reach. Each series has the same dates.</summary>
    public IReadOnlyList<(DateOnly Date, long Cents)> Earlier { get; init; } = [];

    /// <summary>Its name for the whole line: "Saved, then forecast".</summary>
    public string FullName => Past is null ? Name : $"{Past}, then {char.ToLowerInvariant(Name[0])}{Name[1..]}";
}

/// <summary>A dated event that explains a change in a line, such as "Interest only ends".</summary>
public sealed record ChartMark(DateOnly Date, string Text);

/// <summary>Between which amounts a line is likely to be on a date.</summary>
public sealed record ChartRange(DateOnly Date, long LowCents, long HighCents);

/// <summary>A money axis with round steps, and places on it. Amounts are cents; only positions on the page are fractions.</summary>
public sealed record ChartScale(long Min, long Max, long Step)
{
    private const long Dollar = 100;

    /// <summary>
    /// The scale with the smallest round step that holds every amount from <paramref name="minCents"/> to <paramref name="maxCents"/>
    /// in at most <paramref name="ticks"/> steps. Zero is a tick whenever the scale crosses it.
    /// </summary>
    public static ChartScale Nice(long minCents, long maxCents, int ticks = 4)
    {
        var (low, high) = (minCents, maxCents);
        // Something to draw when every amount is the same.
        if (low == high) (low, high) = (low - 100 * Dollar, high + 100 * Dollar);
        for (var size = Dollar; ; size *= 10)
        {
            foreach (var step in (ReadOnlySpan<long>)[size, 2 * size, 5 * size])
            {
                var (first, last) = (FloorDiv(low, step), -FloorDiv(-high, step));
                if (last - first <= ticks) return new(first * step, last * step, step);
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
    public string TickLabel(long tick) => Short(tick, Step);

    /// <summary>An amount rounded to about three figures: <c>$684k</c>.</summary>
    public static string Label(long cents)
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

    /// <summary>
    /// How many dates to step between labels so that they don't touch: a week or a year where it can.
    /// <paramref name="space"/> is the room each date has and <paramref name="letters"/> the length of a label.
    /// </summary>
    public static int LabelEvery(double space, int letters, bool daily = false)
    {
        int[] steps = daily ? [1, 2, 7, 14, 28, 56, 91] : [1, 2, 3, 6, 12, 24, 36, 60, 120];
        return steps.FirstOrDefault(n => n * space >= 6.6 * letters + 14, steps[^1] * 2);
    }

    private static long Power(int places) => places switch { 1 => 10, 2 => 100, _ => 1000 };

    private static long FloorDiv(long value, long by) => value / by - (value % by < 0 ? 1 : 0);

    /// <summary>A position in an SVG attribute, whatever language the server runs in.</summary>
    public static string At(double position) => position.ToString("0.#", CultureInfo.InvariantCulture);
}
