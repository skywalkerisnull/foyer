using System.Globalization;
using System.Text.RegularExpressions;

namespace Feeding.Module.Web;

/// <summary>A chart's table as a spreadsheet can use it: dates it can put in order, and lengths of time it can add up. The page's own is for reading.</summary>
public static partial class ChartFigures
{
    private const string None = "\u2013";

    public static (IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows) For(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var made = Enumerable.Range(0, columns.Count).SelectMany(n => Column(columns[n], [.. rows.Select(r => r[n])])).ToList();
        return ([.. made.Select(c => c.Name)], [.. rows.Select((_, row) => (IReadOnlyList<string>)[.. made.Select(c => c.Cells[row])])]);
    }

    /// <summary>A column is of one sort, or it's words: a note that begins as a length does stays as it was written.</summary>
    private static IEnumerable<(string Name, IReadOnlyList<string> Cells)> Column(string name, IReadOnlyList<string> cells)
    {
        var some = cells.Where(c => c is not ("" or None)).ToList();
        // "5 in 24h of 4" is three figures, and the last two say whether the first was too many.
        if (some.Count > 0 && some.All(c => Most().IsMatch(c)))
            return [(name, Part("n")), (name + ", hours", Part("h")), (name + ", allowed", Part("of"))];
        var minutes = some.Count > 0 && some.All(c => Length().IsMatch(c));
        return [(minutes ? name + ", minutes" : name, [.. cells.Select(c => c == None ? "" : minutes && c.Length > 0 ? Minutes(c) : Dated(c))])];

        IReadOnlyList<string> Part(string of) => [.. cells.Select(c => Most().Match(c).Groups[of].Value)];
    }

    private static string Minutes(string length) => Length().Match(length) is var m
        ? (Figure(m.Groups["h"]) * 60 + Figure(m.Groups["m"])).ToString(CultureInfo.InvariantCulture) : length;

    private static int Figure(Group of) => of.Success ? int.Parse(of.Value, CultureInfo.InvariantCulture) : 0;

    private static string Dated(string cell) => Day().Match(cell) is { Success: true } d ? $"{d.Groups["y"]}-{d.Groups["m"]}-{d.Groups["d"]}{d.Groups["at"]}" : cell;

    [GeneratedRegex(@"^(?=\d)((?<h>\d+)h)?\s?((?<m>\d+)m)?$")]
    private static partial Regex Length();

    [GeneratedRegex(@"^(?<n>\d+) in (?<h>\d+)h( of (?<of>\d+))?$")]
    private static partial Regex Most();

    [GeneratedRegex(@"^(?<d>\d\d)/(?<m>\d\d)/(?<y>\d{4})(?<at> \d\d:\d\d)?(, so far)?$")]
    private static partial Regex Day();
}
