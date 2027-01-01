using Tablinum.Web;

namespace Tablinum.Bins;

/// <summary>How bins are said. A bin's colour never stands alone: its name is always with it.</summary>
public static class BinWords
{
    /// <summary>"Red and 2 green", "Red, yellow and green".</summary>
    public static string Names(IEnumerable<(string Name, int Count)> bins)
    {
        var all = bins.Select(b => b.Count > 1 ? $"{b.Count} {Text.InSentence(b.Name)}" : Text.InSentence(b.Name)).ToList();
        return Text.Capital(List(all));
    }

    public static string List(IReadOnlyList<string> all) => all.Count switch { 0 => "", 1 => all[0], _ => $"{string.Join(", ", all.Take(all.Count - 1))} and {all[^1]}" };

    /// <summary>What a bin is in the names of: "Red bin", "Green bin, 2 of them".</summary>
    public static string Bin(string name, int count = 1) => (name.EndsWith("bin", StringComparison.OrdinalIgnoreCase) ? name : name + " bin") + (count > 1 ? $", {count} of them" : "");

    /// <summary>"Red and yellow. Green only if it's full".</summary>
    public static string Which(string names, string ifFull) => names.Length == 0 ? $"{ifFull}, only if full" : ifFull.Length == 0 ? names : $"{names}. {ifFull} only if full";

    public static string About(DateOnly day) => $"bins:{day:yyyy-MM-dd}";
    public static string AboutIn(DateOnly day) => $"bins-in:{day:yyyy-MM-dd}";
}
