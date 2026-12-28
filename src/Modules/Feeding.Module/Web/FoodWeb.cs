using Feeding.Contracts.V1;

namespace Feeding.Module.Web;

/// <summary>
/// Where everything goes in the drawing of what's made from what: a row for each step, from the milk down to the meals, and then what's in nothing.
/// It's always all of it, so that a filter moves nothing. Figures are pixels.
/// </summary>
public sealed record FoodWeb(IReadOnlyList<FoodWeb.Node> Nodes, IReadOnlyList<FoodWeb.Link> Links, int Width, int Height, int? AloneAt)
{
    public const int Tall = 44;
    private const int Gap = 10, Between = 40, Edge = 8, Most = 820, Longest = 26;

    /// <param name="X">Its left side.</param>
    /// <param name="Name">Cut short when it's long.</param>
    public sealed record Node(FoodItem Item, string Name, int X, int Y, int Wide)
    {
        public int Middle => X + Wide / 2;
    }

    /// <summary>From something to what's made with it.</summary>
    public sealed record Link(FoodItem From, FoodItem To, string Path);

    public static FoodWeb Of(IReadOnlyList<Food> foods, IReadOnlyList<FoodItem> items)
    {
        var byKey = items.ToDictionary(i => i.Key);
        var above = foods.ToDictionary(f => $"food-{f.Id}", f => f.MadeFrom);
        var pairs = items.SelectMany(to => (to.Meal is { } meal ? meal.Foods.Select(f => f.FoodId) : above[to.Key]).Distinct().Select(id => byKey.GetValueOrDefault($"food-{id}")).OfType<FoodItem>().Select(from => (From: from, To: to))).ToList();
        var (up, down) = (pairs.ToLookup(p => p.To.Key, p => p.From.Key), pairs.ToLookup(p => p.From.Key, p => p.To.Key));

        var steps = new Dictionary<string, int>();
        var linked = items.Where(i => up.Contains(i.Key) || down.Contains(i.Key)).ToList();
        foreach (var item in linked.Where(i => i.Meal is null)) StepOf(item.Key, []);
        // Every meal is on the last row, however little there is to it.
        var last = steps.Values.DefaultIfEmpty(-1).Max() + 1;
        foreach (var item in linked.Where(i => i.Meal is not null)) steps[item.Key] = last;

        // Each near what it's linked to, so that fewer lines cross. Where it is on its row is all that's compared, from 0 to 1.
        var rows = linked.GroupBy(i => steps[i.Key]).OrderBy(g => g.Key).Select(g => g.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList()).ToList();
        var at = new Dictionary<string, double>();
        foreach (var row in rows) Number(row);
        for (var turn = 0; turn < 8; turn++)
            foreach (var row in turn % 2 == 0 ? rows : rows.AsEnumerable().Reverse())
            {
                var near = turn % 2 == 0 ? up : down;
                var sorted = row.OrderBy(i => near[i.Key].Select(k => at[k]).DefaultIfEmpty(at[i.Key]).Average()).ToList();
                row.Clear();
                row.AddRange(sorted);
                Number(row);
            }

        var alone = items.Where(i => !up.Contains(i.Key) && !down.Contains(i.Key)).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        List<(int Y, List<(FoodItem Item, string Name, int Wide)> On)> lines = [];
        var y = Edge;
        foreach (var row in rows) y = Lay(row, y, across: true) + Between;
        int? aloneAt = alone.Count == 0 ? null : rows.Count == 0 ? y + 14 : y;
        if (aloneAt is { } heading) y = Lay(alone, heading + 12, across: false);
        else if (rows.Count > 0) y -= Between;

        var width = lines.Select(l => Wide(l.On)).DefaultIfEmpty(0).Max() + 2 * Edge;
        List<Node> nodes = [];
        foreach (var (top, on) in lines)
        {
            // What's on its own reads as a list, from the left.
            var x = aloneAt is { } from && top > from ? Edge : (width - Wide(on)) / 2;
            foreach (var (item, name, wide) in on)
            {
                nodes.Add(new(item, name, x, top, wide));
                x += wide + Gap;
            }
        }

        var placed = nodes.ToDictionary(n => n.Item.Key);
        return new(nodes, [.. pairs.Select(p => new Link(p.From, p.To, Path(placed[p.From.Key], placed[p.To.Key])))], width, y + Edge, aloneAt);

        // The longest way down to it. Two each made from the other, as today's app allows, have to stop somewhere.
        int StepOf(string key, HashSet<string> path)
        {
            if (steps.TryGetValue(key, out var known)) return known;
            path.Add(key);
            var step = up[key].Where(k => !path.Contains(k)).Select(k => StepOf(k, path) + 1).DefaultIfEmpty(0).Max();
            path.Remove(key);
            return steps[key] = step;
        }

        void Number(List<FoodItem> row)
        {
            for (var n = 0; n < row.Count; n++) at[row[n].Key] = (n + 0.5) / row.Count;
        }

        // On as many lines as it takes, and gives where the next may begin.
        int Lay(List<FoodItem> row, int top, bool across)
        {
            var boxes = row.Select(i => Box(i)).ToList();
            var many = Math.Max(1, (int)Math.Ceiling((Wide(boxes) + Gap) / (double)Most));
            while (true)
            {
                // Dealt out in turn, so that each stays at its own end of the row, or else read along.
                var each = (int)Math.Ceiling(boxes.Count / (double)many);
                var dealt = boxes.Select((b, n) => (b, Line: across ? n % many : n / each)).GroupBy(b => b.Line, b => b.b).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
                if (many < boxes.Count && dealt.Any(l => Wide(l) > Most))
                {
                    many++;
                    continue;
                }

                foreach (var line in dealt)
                {
                    lines.Add((top, line));
                    top += Tall + Gap;
                }

                return top - Gap;
            }
        }
    }

    private static int Wide(List<(FoodItem, string, int Wide)> line) => line.Sum(b => b.Wide) + Gap * Math.Max(0, line.Count - 1);

    private static (FoodItem, string, int) Box(FoodItem item)
    {
        var name = item.Name.Length <= Longest ? item.Name : item.Name[..(Longest - 1)].TrimEnd() + "\u2026";
        return (item, name, 44 + (int)Math.Ceiling(name.Length * 8.6) + (item.Allergen ? 16 : 0) + (item.Meal is null ? 0 : 40));
    }

    /// <summary>Down from under the one to just over the other, or up again when they're each made from the other.</summary>
    private static string Path(Node from, Node to)
    {
        var (start, end) = (from.Y + Tall, to.Y - 3);
        var bend = Math.Max(24, Math.Abs(end - start) / 2);
        return $"M{from.Middle} {start}C{from.Middle} {start + bend} {to.Middle} {end - bend} {to.Middle} {end}";
    }
}
