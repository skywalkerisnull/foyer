using System.Globalization;
using System.Text.RegularExpressions;

namespace Potager.Rules;

/// <summary>More beds like one that's there: what they're called and where they go.</summary>
public static partial class Copies
{
    /// <summary>As many as one person's changes to the map can be undone.</summary>
    public const int Most = 20;
    private const int Gap = 10, Far = 40;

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
    public static IReadOnlyList<(int X, int Y)> Places(Rect bed, IEnumerable<Rect> there, int gardenWidth, int gardenLength, int count)
    {
        var (taken, found) = (there.ToList(), new List<(int, int)>());
        var (sin, cos) = Math.SinCos(bed.Turn * Math.PI / 180);
        foreach (var (row, along) in from row in Out() from along in Out() where (row, along) != (0, 0) select (row, along))
        {
            if (found.Count == count) break;
            var (across, down) = (along * (bed.Width + Gap), row * (bed.Length + Gap));
            var next = bed with { X = (int)Math.Round(bed.X + across * cos - down * sin), Y = (int)Math.Round(bed.Y + across * sin + down * cos) };
            if (!MapGeometry.Within(next, gardenWidth, gardenLength) || taken.Exists(t => MapGeometry.Overlap(t, next))) continue;
            taken.Add(next);
            found.Add((next.X, next.Y));
        }

        return found;
    }

    /// <summary>0, 1, 2 and on, then -1, -2.</summary>
    private static IEnumerable<int> Out() => Enumerable.Range(0, Far + 1).Concat(Enumerable.Range(1, Far).Select(n => -n));
}
