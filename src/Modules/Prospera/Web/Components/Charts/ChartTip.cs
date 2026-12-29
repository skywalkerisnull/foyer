using System.Text.Json;

namespace Prospera.Server.Web.Components.Charts;

/// <summary>What js/charts.js reads from a chart to show the tooltip. The browser shows the same text itself when there is no script.</summary>
internal static class ChartTip
{
    /// <summary>What the tooltip calls the range, before "$41,000 to $63,000".</summary>
    public const string Likely = "Likely";

    /// <summary>
    /// Each series' name and look, in the order the text has them, as <c>[["Alex","s-p1"]]</c>. What series add up to comes before them
    /// and has no look: the <paramref name="total"/>, or each group, whose parts are marked as such.
    /// A line that becomes a forecast has its name up to then last.
    /// </summary>
    /// <param name="likely">Whether some dates say between which amounts the line is likely to be, which comes last.</param>
    public static string Names(IReadOnlyCollection<ChartSeries> series, string? total = null, bool likely = false)
    {
        var groups = series.GroupBy(s => s.Group).ToList();
        var names = groups.Count > 1
            ? groups.SelectMany(g => g.Select(s => new string?[] { s.Name, s.Class, "part" }).Prepend([g.Key, null]))
            : series.Select(s => s.Past is null ? new string?[] { s.Name, s.Class } : [s.Name, s.Class, null, s.Past]);
        if (likely) names = names.Append([Likely, null]);
        return JsonSerializer.Serialize(total is null ? names : names.Prepend([total, null]));
    }

    /// <summary><c>Jan 2027: Forecast $15,820; Goal $18,000</c>. The script takes it apart by the names, so its form is fixed.</summary>
    public static string Text(string date, IEnumerable<(string Name, string Amount)> parts) =>
        $"{date}: {string.Join("; ", parts.Select(p => $"{p.Name} {p.Amount}"))}";
}
