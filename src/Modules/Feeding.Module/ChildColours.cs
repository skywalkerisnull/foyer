namespace Feeding.Module;

/// <summary>
/// The colours a child may have, by name; what each looks like is in feeding.css. There's no red, amber or orange, which warnings are, and no violet, which is Lumen's.
/// The name is always there too: the colour is never the only sign of who.
/// </summary>
public static class ChildColours
{
    /// <summary>In the order they're given out, those furthest apart first.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> All =
        [("blue", "Blue"), ("pink", "Pink"), ("green", "Green"), ("plum", "Plum"), ("teal", "Teal"), ("olive", "Olive"), ("navy", "Navy"), ("slate", "Slate")];

    public static bool Is(string colour) => All.Any(c => c.Id == colour);

    /// <summary>Each child's: what was chosen, or the first that nobody else has, going by who was added first. Past eight they're gone round again.</summary>
    public static IReadOnlyDictionary<int, string> Of(IEnumerable<(int Id, string? Chosen)> children)
    {
        var all = children.OrderBy(c => c.Id).ToList();
        var given = all.Where(c => c.Chosen is { } colour && Is(colour)).ToDictionary(c => c.Id, c => c.Chosen!);
        foreach (var (id, _) in all.Where(c => !given.ContainsKey(c.Id))) given[id] = Next(given.Values);
        return given;
    }

    /// <summary>The first not among these, or the one that's had least.</summary>
    public static string Next(IEnumerable<string> taken)
    {
        var had = taken.ToList();
        return All.MinBy(c => had.Count(t => t == c.Id)).Id;
    }
}
