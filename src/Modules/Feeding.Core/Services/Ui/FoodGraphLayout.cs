namespace Feeding.Services.Ui;

/// <summary>
/// Layered DAG layout for the Manage Foods graph view. Direct C# port of the
/// JS `buildLayout` from docs/claude-design-v4/feeding/project/manage-foods.jsx.
///
/// Logical layout (top → bottom):
///   row 0..N = food layers, where layer = longest path from any root
///   row N+1  = meals (one row, pointing UP at their component foods)
///
/// Wide logical rows split into multiple physical sub-rows so the world stays
/// at a manageable width and text is readable at fit-to-screen zoom.
///
/// Pure compute — no DOM / Blazor dependencies — so it's covered by plain
/// NUnit tests, not bUnit ones.
/// </summary>
public static class FoodGraphLayout
{
    private static readonly string[] ClassOrder =
    {
        "allergen", "dairy", "grain", "protein", "iron-rich", "vegetable", "fruit", "reactive", "general",
    };

    public sealed record Options(
        double PadX = 60,
        double LevelHeight = 130,
        double TopPad = 110,
        double MinGap = 20,
        double MinWidth = 1400,
        double MaxRowWidth = 2000);

    public sealed record NodePosition(string Id, double X, double Y, double Width, double Height, int PhysicalRow, int LogicalRow, bool IsMeal);

    public sealed record Result(
        IReadOnlyDictionary<string, NodePosition> Nodes,
        IReadOnlyList<IReadOnlyList<string>> Rows,
        IReadOnlyList<int> RowLogical,
        double Width,
        double Height,
        int MaxFoodLayer,
        double LevelHeight,
        double TopPad);

    /// <summary>
    /// Builds a layered layout for a set of foods and meals.
    /// <paramref name="parentIdsByFoodId"/> is a flat map from food id (the
    /// numeric SolidFood.Id) to its parent food ids — for foods with no
    /// parents pass an empty list. Meals are positioned on the row below the
    /// deepest food layer.
    /// </summary>
    public static Result Build(
        IReadOnlyList<GraphFood> foods,
        IReadOnlyList<GraphMeal> meals,
        Options? options = null)
    {
        var opts = options ?? new Options();

        // 1. Compute layer for each food — longest path from any root.
        var layer = new Dictionary<string, int>();
        foreach (var f in foods)
        {
            if (f.ParentIds.Count == 0)
                layer[FoodKey(f.Id)] = 0;
        }

        for (var it = 0; it < 25; it++)
        {
            var dirty = false;
            foreach (var f in foods)
            {
                if (f.ParentIds.Count == 0) continue;
                var parentLayers = f.ParentIds
                    .Select(p => layer.TryGetValue(FoodKey(p), out var l) ? (int?)l : null)
                    .ToList();
                if (parentLayers.Any(l => l is null)) continue;
                var newL = parentLayers.Max()!.Value + 1;
                var key = FoodKey(f.Id);
                if (!layer.TryGetValue(key, out var existing) || existing != newL)
                {
                    layer[key] = newL;
                    dirty = true;
                }
            }
            if (!dirty) break;
        }
        foreach (var f in foods)
        {
            var key = FoodKey(f.Id);
            if (!layer.ContainsKey(key)) layer[key] = 0;
        }

        var maxFoodLayer = layer.Count == 0 ? 0 : layer.Values.Max();
        var mealRow = maxFoodLayer + 1;
        var logicalRows = maxFoodLayer + 2;

        // 2. Bucket nodes into logical rows.
        var logical = Enumerable.Range(0, logicalRows)
            .Select(_ => new List<RowNode>())
            .ToList();

        foreach (var m in meals)
            logical[mealRow].Add(new RowNode(MealKey(m.Id), true, m.Name, null, Array.Empty<int>()));

        foreach (var f in foods)
            logical[layer[FoodKey(f.Id)]].Add(
                new RowNode(FoodKey(f.Id), false, f.Name, f, f.ParentIds));

        // 3. Estimate widths.
        foreach (var bucket in logical)
        {
            foreach (var n in bucket)
            {
                n.Width = EstimateWidth(n);
            }
        }

        // 4. Sort each logical row by classification then split into physical
        //    sub-rows so no physical row exceeds MaxRowWidth.
        var rows = new List<List<RowNode>>();
        var rowLogical = new List<int>();

        for (var logL = 0; logL < logical.Count; logL++)
        {
            var bucket = logical[logL];
            bucket.Sort((a, b) =>
            {
                var pa = Array.IndexOf(ClassOrder, PrimaryClass(a));
                var pb = Array.IndexOf(ClassOrder, PrimaryClass(b));
                if (pa != pb) return pa.CompareTo(pb);
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            var required = bucket.Sum(n => n.Width)
                + Math.Max(0, bucket.Count - 1) * opts.MinGap
                + opts.PadX * 2;
            if (required <= opts.MaxRowWidth || bucket.Count < 10)
            {
                rows.Add(bucket);
                rowLogical.Add(logL);
                continue;
            }

            var numChunks = Math.Max(2, (int)Math.Ceiling(required / opts.MaxRowWidth));
            var perChunk = (int)Math.Ceiling((double)bucket.Count / numChunks);
            for (var i = 0; i < numChunks; i++)
            {
                var chunk = bucket.Skip(i * perChunk).Take(perChunk).ToList();
                if (chunk.Count > 0)
                {
                    rows.Add(chunk);
                    rowLogical.Add(logL);
                }
            }
        }

        // 5. World width = widest row.
        double WidthFor(IReadOnlyList<RowNode> b)
            => b.Sum(n => n.Width)
               + Math.Max(0, b.Count - 1) * opts.MinGap
               + opts.PadX * 2;
        var worldWidth = Math.Max(opts.MinWidth, rows.Count == 0 ? opts.MinWidth : rows.Max(WidthFor));

        // 6. Even-spacing layout per row.
        var nodes = new Dictionary<string, NodePosition>();
        void LayoutRow(IReadOnlyList<RowNode> b, int physRow)
        {
            if (b.Count == 0) return;
            var sumW = b.Sum(n => n.Width);
            var slack = Math.Max(opts.MinGap * (b.Count - 1), worldWidth - opts.PadX * 2 - sumW);
            var gap = b.Count > 1 ? slack / (b.Count - 1) : 0;
            var x = opts.PadX;
            if (b.Count == 1) x = (worldWidth - b[0].Width) / 2;
            foreach (var n in b)
            {
                var height = n.IsMeal ? 34d : 26d;
                nodes[n.Id] = new NodePosition(
                    n.Id,
                    x + n.Width / 2,
                    opts.TopPad + physRow * opts.LevelHeight,
                    n.Width,
                    height,
                    physRow,
                    rowLogical[physRow],
                    n.IsMeal);
                x += n.Width + gap;
            }
        }

        for (var r = 0; r < rows.Count; r++) LayoutRow(rows[r], r);

        // 7. Barycenter sweeps — keeps multi-parent edges from crossing.
        var childrenByParent = new Dictionary<string, List<string>>();
        foreach (var f in foods)
        {
            foreach (var p in f.ParentIds)
            {
                if (!childrenByParent.TryGetValue(FoodKey(p), out var list))
                {
                    list = new List<string>();
                    childrenByParent[FoodKey(p)] = list;
                }
                list.Add(FoodKey(f.Id));
            }
        }

        double BarycenterDown(string id)
        {
            if (id.StartsWith("meal:", StringComparison.Ordinal)) return nodes[id].X;
            var foodId = ParseFoodId(id);
            var food = foods.FirstOrDefault(f => f.Id == foodId);
            if (food == null) return nodes[id].X;
            var xs = food.ParentIds
                .Select(p => nodes.TryGetValue(FoodKey(p), out var pos) ? (double?)pos.X : null)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .ToList();
            return xs.Count > 0 ? xs.Average() : nodes[id].X;
        }

        double BarycenterUp(string id)
        {
            if (id.StartsWith("meal:", StringComparison.Ordinal))
            {
                var mealId = ParseMealId(id);
                var meal = meals.FirstOrDefault(m => m.Id == mealId);
                if (meal == null) return nodes[id].X;
                var xs = meal.ComponentFoodIds
                    .Select(c => nodes.TryGetValue(FoodKey(c), out var pos) ? (double?)pos.X : null)
                    .Where(x => x.HasValue)
                    .Select(x => x!.Value)
                    .ToList();
                return xs.Count > 0 ? xs.Average() : nodes[id].X;
            }
            if (!childrenByParent.TryGetValue(id, out var kids)) return nodes[id].X;
            var kidXs = kids
                .Select(k => nodes.TryGetValue(k, out var pos) ? (double?)pos.X : null)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .ToList();
            return kidXs.Count > 0 ? kidXs.Average() : nodes[id].X;
        }

        for (var sweep = 0; sweep < 6; sweep++)
        {
            for (var r = 1; r < rows.Count; r++)
            {
                rows[r].Sort((a, b) => BarycenterDown(a.Id).CompareTo(BarycenterDown(b.Id)));
                LayoutRow(rows[r], r);
            }
            for (var r = rows.Count - 2; r >= 0; r--)
            {
                rows[r].Sort((a, b) => BarycenterUp(a.Id).CompareTo(BarycenterUp(b.Id)));
                LayoutRow(rows[r], r);
            }
        }

        var height = opts.TopPad + Math.Max(0, rows.Count - 1) * opts.LevelHeight + 110;

        return new Result(
            nodes,
            rows.Select(r => (IReadOnlyList<string>)r.Select(n => n.Id).ToList()).ToList(),
            rowLogical,
            worldWidth,
            height,
            maxFoodLayer,
            opts.LevelHeight,
            opts.TopPad);
    }

    public static string FoodKey(int id) => $"food:{id}";
    public static string MealKey(int id) => $"meal:{id}";
    public static int? ParseFoodId(string key) =>
        key.StartsWith("food:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(5), out var i) ? i : (int?)null;
    public static int? ParseMealId(string key) =>
        key.StartsWith("meal:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(5), out var i) ? i : (int?)null;

    public static string RowLabel(int logicalRow, int maxFoodLayer)
    {
        if (logicalRow == maxFoodLayer + 1) return "Meals";
        if (logicalRow == 0) return "Roots";
        if (logicalRow == 1) return "Foods";
        if (logicalRow == 2) return "Sub-foods";
        if (logicalRow == 3) return "Variants";
        return $"Layer {logicalRow}";
    }

    private static double EstimateWidth(RowNode n)
    {
        if (n.IsMeal) return 70 + n.Name.Length * 7.2;
        var multiParent = (n.Food?.ParentIds.Count ?? 0) > 1 ? 20 : 0;
        return 32 + n.Name.Length * 7.2 + multiParent;
    }

    private static string PrimaryClass(RowNode n)
    {
        if (n.IsMeal) return "general";
        var tags = n.Food?.Tags ?? Array.Empty<string>();
        foreach (var c in ClassOrder)
        {
            if (tags.Contains(c, StringComparer.OrdinalIgnoreCase)) return c;
        }
        return "general";
    }

    private sealed class RowNode
    {
        public RowNode(string id, bool isMeal, string name, GraphFood? food, IReadOnlyList<int> parentIds)
        {
            Id = id; IsMeal = isMeal; Name = name; Food = food; ParentIds = parentIds;
        }
        public string Id { get; }
        public bool IsMeal { get; }
        public string Name { get; }
        public GraphFood? Food { get; }
        public IReadOnlyList<int> ParentIds { get; }
        public double Width { get; set; }
    }
}

public sealed record GraphFood(
    int Id,
    string Name,
    IReadOnlyList<int> ParentIds,
    IReadOnlyList<string> Tags);

public sealed record GraphMeal(
    int Id,
    string Name,
    IReadOnlyList<int> ComponentFoodIds);
