using Mise.Contracts.Cooking.V1;

namespace Mise.Server.Web;

/// <summary>A step on the time strip: which line of its dish it's on, and where, in percent of the strip.</summary>
public sealed record CookStripBlock(CookStep Step, int Row, double Left, double Width);

/// <summary>One dish on the time strip (the only one, unnamed, for a recipe by itself). It has a second line when two of its steps go on at once.</summary>
public sealed record CookStripLane(string Dish, int Rows, IReadOnlyList<CookStripBlock> Blocks);

/// <summary>
/// The whole cook to scale (ADR-0014), or the part under way of one over several days. Pure. A timed step is as long as its minutes; what has no time of its own shares
/// the gap before the next timed step. Every block is wide enough to press, which can start one a little late; the end of the strip is always the end of the cook.
/// </summary>
public sealed record CookStrip(DateTimeOffset From, DateTimeOffset To, bool Eats, IReadOnlyList<CookStripLane> Lanes)
{
    /// <summary>The narrowest block, in percent of the strip; less when a line has more than would fit.</summary>
    public const double Narrowest = 4;

    public int Rows => Lanes.Sum(l => l.Rows);

    /// <summary>Where a moment is, in percent; the ends for one outside the strip.</summary>
    public double At(DateTimeOffset when) => Math.Clamp((when - From) / (To - From) * 100, 0, 100);

    /// <summary>The strip for a session's plan: the part its first step still to do is in. Null when nothing in it takes any time.</summary>
    public static CookStrip? For(CookSession session)
    {
        if (session.Plan is not { ServeTime: not null } plan) return null;
        var number = CookText.CurrentStep(session);
        var part = plan.Parts.Count == 0 ? null : plan.Parts.FirstOrDefault(p => p.Number == plan.Steps.FirstOrDefault(s => s.Number == number)?.Part);
        var steps = plan.Steps.Where(s => s.StartTime is not null && (part is null || s.Part == part.Number)).OrderBy(s => s.Number).ToList();
        if (steps.Count == 0) return null;

        var from = steps.Min(Start);
        if ((part is null ? plan.StartTime : part.StartTime) is { } begins && begins.ToDateTimeOffset() < from) from = begins.ToDateTimeOffset();
        var eats = part?.WaitEndTime is null;
        var to = (eats ? plan.ServeTime : part!.EndTime).ToDateTimeOffset();
        if (to <= from) return null;

        var strip = new CookStrip(from, to, eats, []);
        return strip with { Lanes = [.. steps.GroupBy(s => s.Dish).OrderBy(d => Place(plan, d.Key)).Select(d => strip.Lane(d.Key, [.. d]))] };
    }

    private static int Place(CookPlan plan, string dish) => plan.Dishes.ToList().FindIndex(d => d.Title == dish);

    private static DateTimeOffset Start(CookStep step) => step.StartTime.ToDateTimeOffset();

    private CookStripLane Lane(string dish, IReadOnlyList<CookStep> steps)
    {
        var rows = new List<List<(CookStep Step, double Left, double Right)>>();
        foreach (var (step, start, end) in Spans(steps))
        {
            var row = rows.FirstOrDefault(r => r[^1].Right <= At(start) + 0.001);
            if (row is null) rows.Add(row = []);
            row.Add((step, At(start), At(end)));
        }

        return new CookStripLane(dish, rows.Count, [.. rows.SelectMany((r, i) => Fit(r, i)).OrderBy(b => b.Step.Number)]);
    }

    /// <summary>When each step is. Those with no minutes of their own share the time until the next step that comes later.</summary>
    private IEnumerable<(CookStep Step, DateTimeOffset Start, DateTimeOffset End)> Spans(IReadOnlyList<CookStep> steps)
    {
        for (var i = 0; i < steps.Count;)
        {
            var start = Start(steps[i]);
            if (steps[i].Minutes > 0)
            {
                yield return (steps[i], start, start.AddMinutes(steps[i].Minutes));
                i++;
                continue;
            }

            var together = steps.Skip(i).TakeWhile(s => s.Minutes == 0 && Start(s) == start).Count();
            var until = i + together < steps.Count ? Start(steps[i + together]) : To;
            var each = until > start ? (until - start) / together : TimeSpan.Zero;
            for (var n = 0; n < together; n++) yield return (steps[i + n], start + each * n, start + each * (n + 1));
            i += together;
        }
    }

    /// <summary>One line's blocks, each at least <see cref="Narrowest"/>: pushed right past the one before, then back inside the strip.</summary>
    private static IEnumerable<CookStripBlock> Fit(List<(CookStep Step, double Left, double Right)> row, int index)
    {
        var least = Math.Min(Narrowest, 100.0 / row.Count);
        var left = new double[row.Count];
        var right = new double[row.Count];
        for (var i = 0; i < row.Count; i++)
        {
            left[i] = Math.Max(row[i].Left, i == 0 ? 0 : right[i - 1]);
            right[i] = Math.Max(row[i].Right, left[i] + least);
        }

        for (var i = row.Count - 1; i >= 0; i--)
        {
            right[i] = Math.Min(right[i], i == row.Count - 1 ? 100 : left[i + 1]);
            left[i] = Math.Min(left[i], right[i] - least);
        }

        return row.Select((b, i) => new CookStripBlock(b.Step, index, Math.Max(0, left[i]), right[i] - Math.Max(0, left[i])));
    }
}
