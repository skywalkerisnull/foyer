using System.Globalization;
using System.Text.RegularExpressions;

namespace Potager.Rules;

/// <summary>More beds like one that's there: what they're called and where they go.</summary>
public static partial class Copies
{
    /// <summary>As many as one person's changes to the map can be undone, unless the home has it otherwise.</summary>
    public const int Most = 20;
    private const int Far = 40;
    /// <summary>How far apart they go, in centimetres, unless the home has it otherwise.</summary>
    public const int Gap = 10;

    [GeneratedRegex(@"^(.*?)(\d{1,4})$")] private static partial Regex Numbered();

    /// <summary>The next numbers that are free: "Small box 2" after "Small box" or "Small box 1".</summary>
    /// <param name="taken">Every bed's name, in lower case.</param>
    public static IReadOnlyList<string> Names(string name, IReadOnlySet<string> taken, int count)
    {
        var (stem, last) = Numbered().Match(name) is { Success: true } m ? (m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : (name + " ", 1);
        string With(int n) => $"{(stem.Length + $"{n}".Length > 60 ? stem.TrimEnd()[..(59 - $"{n}".Length)] + " " : stem)}{n}";
        return [.. Enumerable.Range(last + 1, taken.Count + count).Select(With).Where(n => !taken.Contains(n.ToLowerInvariant())).Take(count)];
    }

    /// <summary>Clear places for more of it, in line with it: along its own row to the right, then the left, then the rows below and above. Fewer than asked when there's no more room.</summary>
    public static IReadOnlyList<(int X, int Y)> Places(Rect bed, IEnumerable<Rect> there, int areaWidth, int areaLength, int count, int gap = Gap)
    {
        var (taken, found) = (there.ToList(), new List<(int, int)>());
        var (sin, cos) = Math.SinCos(bed.Turn * Math.PI / 180);
        foreach (var (row, along) in from row in Out() from along in Out() where (row, along) != (0, 0) select (row, along))
        {
            if (found.Count == count) break;
            var (across, down) = (along * (bed.Width + gap), row * (bed.Length + gap));
            var next = bed with { X = (int)Math.Round(bed.X + across * cos - down * sin), Y = (int)Math.Round(bed.Y + across * sin + down * cos) };
            if (!MapGeometry.Within(next, areaWidth, areaLength) || taken.Exists(t => MapGeometry.Overlap(t, next))) continue;
            taken.Add(next);
            found.Add((next.X, next.Y));
        }

        return found;
    }

    /// <summary>All of a name there's room for on a small one: its number, or its first letter.</summary>
    public static string Number(string name) => Numbered().Match(name) is { Success: true } m ? m.Groups[2].Value : name.Length == 0 ? "" : StringInfo.GetNextTextElement(name).ToUpper(CultureInfo.InvariantCulture);

    /// <summary>The first number that's free: "Pot 1", "Pot 2".</summary>
    public static string Next(string what, IReadOnlySet<string> taken) => Enumerable.Range(1, taken.Count + 1).Select(n => $"{what} {n}").First(n => !taken.Contains(n.ToLowerInvariant()));

    /// <summary>Somewhere clear for something this size, as near the middle as there is. The middle itself when there's nowhere.</summary>
    public static (int X, int Y) Clear(int width, int length, IEnumerable<Rect> there, int areaWidth, int areaLength)
    {
        var (taken, x, y) = (there.ToList(), MapGeometry.Snap(areaWidth / 2.0), MapGeometry.Snap(areaLength / 2.0));
        var step = Math.Max(20, MapGeometry.Snap(Math.Max(areaWidth, areaLength) / 40.0));
        foreach (var (across, down) in (from a in Out() from d in Out() select (a * step, d * step)).OrderBy(o => o.Item1 * o.Item1 + o.Item2 * o.Item2))
        {
            var next = new Rect(x + across, y + down, width, length, 0);
            if (MapGeometry.Within(next, areaWidth, areaLength) && !taken.Exists(t => MapGeometry.Overlap(t, next))) return (next.X, next.Y);
        }

        return (x, y);
    }

    /// <summary>0, 1, 2 and on, then -1, -2.</summary>
    private static IEnumerable<int> Out() => Enumerable.Range(0, Far + 1).Concat(Enumerable.Range(1, Far).Select(n => -n));
}
