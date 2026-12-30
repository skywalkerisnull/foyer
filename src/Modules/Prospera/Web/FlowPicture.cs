using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Flows;

namespace Prospera.Server.Web;

/// <summary>What a band shows, which gives its colour and its pattern.</summary>
public enum BandKind { In, Between, Out, Balance }

/// <summary>Where something in the picture is.</summary>
public enum FlowSide { Source, Box, Ending }

/// <summary>A source of money, an account it went through, or where it ended.</summary>
/// <param name="Lines">Its name, on as many lines as it takes.</param>
/// <param name="Amounts">What is under the name.</param>
/// <param name="Name">The whole of its name.</param>
/// <param name="Told">All its amounts.</param>
public sealed record FlowNode(FlowSide Side, BandKind Kind, double X, double Y, double Width, double Height, IReadOnlyList<string> Lines, IReadOnlyList<string> Amounts, string Name, IReadOnlyList<string> Told, string? Href)
{
    public string Title => $"{Name}: {string.Join(", ", Told)}";
}

/// <summary>Money from one node to another, or a stub for a balance that was drawn on or added to.</summary>
/// <param name="Path">As an SVG path: its edge when it is filled, otherwise its middle line.</param>
/// <param name="Label">Its amount; empty for a stub, whose box says it, and on a narrow picture, which has no room for it.</param>
/// <param name="Name">What it is between.</param>
/// <param name="Told">Its amount and what that is made of.</param>
/// <param name="Look">Whether it was seen, when it is a planned one.</param>
public sealed record FlowBand(BandKind Kind, string Path, bool IsFilled, double Thickness, double LabelX, double LabelY, string Label, string Name, string Told, string? Href, BandLook Look = BandLook.Seen)
{
    /// <summary>Whether it goes back to an account that comes before, against the way the picture runs.</summary>
    public bool IsBack { get; init; }
    /// <summary>Which way it goes; none where money only runs one way.</summary>
    public IReadOnlyList<FlowArrow> Arrows { get; init; } = [];
    /// <summary>Which part of its label is at its place, as SVG's <c>text-anchor</c>.</summary>
    public string LabelAnchor { get; init; } = "start";
    public string Title => $"{Name}: {Told}";
}

/// <summary>An arrowhead on a band.</summary>
/// <param name="X">Where its point is.</param>
/// <param name="Angle">Which way it points, in degrees from the right.</param>
/// <param name="Half">Half its height.</param>
public sealed record FlowArrow(double X, double Y, double Angle, double Half);

/// <summary>
/// The flow picture (a Sankey): where every node and band goes. Money runs left to right, from income through the accounts, in the
/// order it reached them, to where it ended. Each band is as thick as its money, and no thinner than can be seen. What each box
/// took in and what left it are equal, with the change in its balance drawn beside it. The narrow one, for a phone, is the same
/// turned to run from top to bottom: a row takes as many as it has room for, and what ends does so right under where it left.
/// It is drawn net, or both ways: then what came back has a lane of its own beside what went, each as thick as its own amount, and the
/// accounts are those of the net one in the same order, with a circle opened at the step that leads back to an account before it.
/// </summary>
public sealed record FlowPicture(double Width, double Height, IReadOnlyList<FlowNode> Nodes, IReadOnlyList<FlowBand> Bands, IReadOnlyList<string> Notes)
{
    /// <summary>More accounts than this are drawn as one, the smallest first.</summary>
    public const int MostBoxes = 12;
    /// <summary>More places than these for money to end are drawn as one.</summary>
    public const int MostSpending = 7, MostKept = 9, MostSources = 7;

    /// <summary>How wide the narrow one is drawn: about what a phone shows it at, and at 360 across, where that is 297, its letters are 12 high.</summary>
    public const double NarrowWidth = 320;

    /// <summary>
    /// The widest that is drawn from left to right with ways back in it, which is what a page 1280 across has room for. It is only shown where all of its
    /// width is, so no letter of it is smaller than it was drawn: otherwise the narrow one is shown.
    /// </summary>
    public const double Widest = 1136;

    /// <summary>The same with none, which is shown from 44rem on. It is drawn no smaller than <see cref="Least"/>, and scrolls inside its card where that has no room.</summary>
    public const double WidestNet = 1012;

    /// <summary>How much room it is shown from, in rem, one of those app.css has as <c>.flow-from-60</c>; null when it is wider than any page has room for.</summary>
    public int? ShownFrom => HasWaysBack ? ShownFroms.Skip(1).Cast<int?>().FirstOrDefault(r => Width <= r * 16) : ShownFroms[0];
    public static readonly IReadOnlyList<int> ShownFroms = [44, 60, 64, 68, 71];

    /// <summary>With no ways back, how wide it is drawn at least, in rem: so that its letters, 12 high, are never under 11. As <c>.flow-least-58</c> in app.css.</summary>
    public int? Least => HasWaysBack ? null : Leasts.Cast<int?>().FirstOrDefault(r => r * 16 * 12 >= Width * 11) ?? Leasts[^1];
    public static readonly IReadOnlyList<int> Leasts = [58, 72, 90, 112, 144];

    private bool HasWaysBack => Bands.Any(b => b.IsBack);

    private const double NameWidth = 124, BarWidth = 8, BoxWidth = 126, EndWidth = 156, GapLeast = 82, GapPlanned = 118, GapMost = 190, Wide = 950;
    private const double Tall = 330, LineHeight = 15, SlotLeast = 17, Between = 14, Thinnest = 2, Filled = 8, StubLength = 16;
    // The narrow one: its money's whole width, the space between two boxes and between two bands that pass a row, and a letter's width.
    private const double NarrowThick = 120, BoxesApart = 10, BandsApart = 4, NarrowStub = 12, Letter = 7.4, Finger = 44;
    // Both ways: the least a lane takes of a box's side, so that its arrowhead is over no amount; a letter of an amount; and how far apart the arrowheads are.
    private const double LaneLeast = 10, AmountLetter = 6.6, ArrowsApart = 22;
    // With many accounts in a row: the least between two columns, and a letter of an amount in a box.
    private const double GapTight = 60, GapClosest = 48, BoxLetter = 7.1;

    /// <summary>How many of each are drawn before the smallest are made one.</summary>
    private sealed record Limits(int Boxes, int Spending, int Kept, int Sources);

    private static readonly Limits Roomy = new(MostBoxes, MostSpending, MostKept, MostSources);
    /// <summary>For the narrow one: the first of these that fits.</summary>
    private static readonly Limits[] Tighter = [new(10, 5, 5, 4), new(6, 3, 3, 3), new(4, 2, 2, 2), new(2, 1, 1, 1)];

    /// <summary>
    /// How the wide one makes room for many accounts in a row. Close: its boxes and what is between them are only as wide as their words. Closest: what goes
    /// back is said by the box it leaves, as on a phone, and not beside its lane.
    /// </summary>
    private enum Fit { Roomy, Close, Closest }

    private sealed class Node(End end, FlowSide side, int column)
    {
        public End End => end;
        public FlowSide Side => side;
        public int Column { get; set; } = column;
        public List<Piece> In { get; } = [];
        public List<Piece> Out { get; } = [];
        public bool IsBend => end is null;
        /// <summary>Whether a way back bends here.</summary>
        public bool IsBack { get; init; }
        /// <summary>The middle of what was left in it, when that is drawn among what leaves.</summary>
        public double StubAt { get; set; }
        public double Y { get; set; }
        public double Height { get; set; }
        public double Middle => Y + (Height / 2);
    }

    /// <summary>A band's way from one column to the next.</summary>
    private sealed class Piece(Node from, Node to, double thickness, bool isBack)
    {
        /// <summary>Whether its money goes the other way.</summary>
        public bool IsBack => isBack;
        public Node From => from;
        public Node To => to;
        public double Thickness => thickness;
        public double FromY { get; set; }
        public double ToY { get; set; }
    }

    /// <summary>Money between two ends, the one the picture has first and the one after it.</summary>
    /// <param name="IsBack">Whether it went from the second to the first.</param>
    private sealed record Flow(End First, End Second, bool IsBack, long Cents, IReadOnlyList<FlowMovement> Movements)
    {
        public End From => IsBack ? Second : First;
        public End To => IsBack ? First : Second;
    }

    /// <param name="Flows">What there is to draw.</param>
    /// <param name="Boxes">The accounts money goes through.</param>
    /// <param name="GivenBack">Both ways, how much of what came into each was a refund and so is in what left it too. The bands have it as less spent.</param>
    /// <param name="Among">What moved among the accounts drawn as one.</param>
    private sealed record Gathered(IReadOnlyList<Flow> Flows, IReadOnlySet<End> Boxes, IReadOnlyDictionary<End, long> GivenBack, long Among);

    /// <summary>Null when nothing moved, so there is nothing to draw.</summary>
    /// <param name="flow">What to draw.</param>
    /// <param name="planned">When it is what was planned, the same movements with what became of each.</param>
    /// <param name="both">Whether what came back is drawn too.</param>
    public static FlowPicture? Of(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned = null, bool both = false)
    {
        FlowPicture? picture = null;
        foreach (var fit in Enum.GetValues<Fit>())
        {
            picture = Of(flow, planned, Roomy, narrow: false, both, fit: fit);
            if (picture is null || picture.Width <= (picture.HasWaysBack ? Widest : WidestNet)) break;
        }

        return picture;
    }

    /// <summary>The same for a phone, from top to bottom.</summary>
    public static FlowPicture? Narrow(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned = null, bool both = false)
    {
        FlowPicture? picture = null;
        foreach (var limits in Tighter)
        {
            // As thick as the net one if it fits. Much that went round is drawn thinner, before any account is left out.
            foreach (var thinner in both ? [0, 0.3, 1] : (double[])[0])
            {
                picture = Of(flow, planned, limits, narrow: true, both, thinner);
                if (picture is null || picture.Width <= NarrowWidth) return picture;
            }
        }

        return picture;
    }

    // Written for the wide one: a column is a row of the narrow one, and up and down are across it.
    private static FlowPicture? Of(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned, Limits limits, bool narrow, bool both, double thinner = 0, Fit fit = Fit.Roomy)
    {
        var isTight = fit != Fit.Roomy;
        var notes = new List<string>();
        var (flows, paysOn, givenBack, among) = Gather(flow, limits, notes, both);
        if (flows.Count == 0) return null;
        // Left to right, an account that nothing goes on from is where its money ended, whatever came back from it: at the far right, among the ends.
        // One that more went out of than came in stays a box, which says what was drawn. So does one with refunds, and the small ones drawn as one: their boxes tell of them.
        if (!narrow) paysOn = paysOn.Where(e => flows.Any(f => f.First == e) || Change(e) < 0 || givenBack.GetValueOrDefault(e) > 0 || e.AccountId == Guid.Empty).ToHashSet();

        var nodes = new Dictionary<(End End, FlowSide Side), Node>();
        var steps = new Dictionary<End, int>();
        var last = paysOn.Select(StepOf).DefaultIfEmpty(0).Max() + 1;
        var ways = new List<(Flow Flow, List<Piece> Pieces)>();
        var sources = flows.Where(f => !f.IsBack && !paysOn.Contains(f.First)).Sum(f => f.Cents);
        var most = Math.Max(flows.Where(f => !paysOn.Contains(f.First)).Sum(f => f.Cents), paysOn.GroupBy(ColumnOf).Select(g => g.Sum(e =>
            Math.Max(flows.Where(f => f.Second == e).Sum(f => f.Cents) + Math.Max(0, -Change(e)), flows.Where(f => f.First == e).Sum(f => f.Cents) + Math.Max(0, Change(e))))).DefaultIfEmpty(1).Max());
        // An end has both lanes on the one side: what went there, and what came back.
        if (!narrow) most = Math.Max(most, flows.Where(f => !paysOn.Contains(f.Second)).Sum(f => f.Cents));
        // However its rows fall, no more passes between two of them than came in or was drawn from a balance. What came back passes twice more: there, and back.
        if (narrow) most = Math.Max(sources + paysOn.Sum(e => Math.Max(0, -Change(e))), both ? flows.Max(f => f.Cents) : 0) + (long)(thinner * 2 * flows.Where(f => f.IsBack).Sum(f => f.Cents));
        double Scale(long cents) => Math.Max(Thinnest, cents * (narrow ? NarrowThick : Tall) / most);
        if (narrow) last = Rows();

        foreach (var each in InOrder())
        {
            // One that passes a column goes between that column's boxes, never behind one.
            var (at, target, pieces) = (NodeOf(each.First, isFirst: true), NodeOf(each.Second, isFirst: false), new List<Piece>());
            while (true)
            {
                var next = at.Column + 1 == target.Column ? target : new Node(null!, FlowSide.Box, at.Column + 1) { Height = Scale(each.Cents), IsBack = each.IsBack };
                pieces.Add(new(at, next, Scale(each.Cents), each.IsBack));
                at.Out.Add(pieces[^1]);
                next.In.Add(pieces[^1]);
                if (next == target) break;
                at = next;
            }

            ways.Add((each, pieces));
        }

        var columns = nodes.Values.Concat(ways.SelectMany(w => w.Pieces).Select(p => p.To).Where(n => n.IsBend)).GroupBy(n => n.Column).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        foreach (var node in nodes.Values.Where(_ => !narrow))
        {
            node.Height = Math.Max(((Words(node).Count + Amounts(node).Length) * LineHeight) + (node.Side == FlowSide.Box ? 12 : 2), Math.Max(OutSlots(node), InSlots(node)));
        }

        double Longest(FlowSide side, double least) => nodes.Values.Where(n => n.Side == side).SelectMany(n => Amounts(n).Select(a => a.Length * BoxLetter).Concat(Words(n).Select(w => w.Length * Letter))).Append(least).Max();
        var (nameWidth, boxWidth, endWidth) = isTight ? (Longest(FlowSide.Source, 60) + 4, Longest(FlowSide.Box, 80) + 14, Longest(FlowSide.Ending, 60) + 8) : (NameWidth, BoxWidth, EndWidth);

        Order(columns);
        if (both) Untangle(columns, narrow ? [.. ways.Where(w => w.Flow.IsBack).Select(w => w.Pieces.SkipLast(1).Select(p => p.To).ToList())] : []);
        var height = narrow ? Place(columns, Apart, NarrowWidth) : Place(columns, (_, _) => Between);
        foreach (var node in columns.SelectMany(c => c)) Ports(node);

        var boxes = last - 1;
        var gap = Math.Clamp((Wide - NameWidth - (2 * BarWidth) - EndWidth - (boxes * BoxWidth)) / (boxes + 1), planned is null ? GapLeast : GapPlanned, GapMost);
        // Rows are further apart where a band goes further across, so that none lies flat. Over the first is room for what is drawn from a balance.
        var tops = new List<double> { nodes.Values.Any(n => n.Column == 0 && DrawnOn(n) > 0) ? NarrowStub : 0 };
        if (narrow) foreach (var column in columns) tops.Add(tops[^1] + DeepOf(column) + Math.Clamp(28 + (0.2 * column.SelectMany(n => n.Out).Select(p => Math.Abs(p.FromY - p.ToY)).DefaultIfEmpty(0).Max()), 36, 72));
        var lefts = new List<double> { nameWidth };
        if (!narrow)
        {
            var gaps = Enumerable.Range(0, last).Select(GapAfter).ToList();
            // One less, so that a sum that isn't whole is never over it.
            var spare = isTight ? Math.Clamp(((flows.Any(f => f.IsBack) ? Widest : WidestNet) - 1 - nameWidth - (2 * BarWidth) - endWidth - (boxes * boxWidth) - gaps.Sum()) / gaps.Count, 0, GapMost) : 0;
            for (var i = 1; i <= last; i++) lefts.Add(lefts[^1] + WidthOf(i - 1) + gaps[i - 1] + spare);
        }

        double LeftOf(int column) => narrow ? tops[column] : lefts[column];
        double WidthOf(int column) => narrow ? DeepOf(columns[column]) : column == 0 || column == last ? BarWidth : boxWidth;

        var bands = new List<FlowBand>();
        foreach (var (each, pieces) in ways)
        {
            var thickness = pieces[0].Thickness;
            var filled = thickness >= Filled;
            // Drawn round its edge, a thick one is as thick going up as going across, and starts and ends straight. So is a way back, whose edge is what is seen of it.
            var path = filled || each.IsBack
                ? $"M{Line(-thickness / 2, false)}L{Line(thickness / 2, true)}Z"
                : $"M{Line(0, false)}";

            var kind = each.IsBack ? BandKind.Between : !paysOn.Contains(each.From) ? BandKind.In : IsOutside(each.To) ? BandKind.Out : BandKind.Between;
            // An amount is where its money leaves.
            var (labelX, labelY) = each.IsBack ? (LeftOf(pieces[^1].To.Column) - 4, pieces[^1].ToY) : (LeftOf(pieces[0].From.Column) + WidthOf(pieces[0].From.Column) + 4, pieces[0].FromY);
            bands.Add(new(kind, path, filled || each.IsBack, thickness, labelX, labelY, narrow ? "" : LabelOf(each),
                $"{Name(each.From, true)} to {Name(each.To, false)}", Told(each), Link(each.From, each.To, each), PlannedView.Look(DuesOf(each)))
            {
                IsBack = each.IsBack, LabelAnchor = each.IsBack ? "end" : "start", Arrows = both && kind == BandKind.Between ? Arrows(pieces, thickness, each.IsBack) : [],
            });

            // From one end to the other, this far above or below its middle.
            string Line(double off, bool back)
            {
                var line = new System.Text.StringBuilder();
                foreach (var piece in back ? pieces.AsEnumerable().Reverse() : pieces)
                {
                    var start = (X: LeftOf(piece.From.Column) + WidthOf(piece.From.Column), Y: piece.FromY + off);
                    var stop = (X: LeftOf(piece.To.Column), Y: piece.ToY + off);
                    if (back) (start, stop) = (stop, start);
                    var middle = (start.X + stop.X) / 2;
                    line.Append($"{(line.Length == 0 ? "" : "L")}{At(start.X, start.Y)}C{At(middle, start.Y)} {At(middle, stop.Y)} {At(stop.X, stop.Y)}");
                }

                return line.ToString();
            }
        }

        foreach (var box in nodes.Values.Where(n => n.Side == FlowSide.Box && Change(n.End) != 0))
        {
            var change = Change(box.End);
            var thickness = Scale(Math.Abs(change));
            var stub = narrow ? NarrowStub : StubLength;
            var (x, y) = both && change > 0 ? (LeftOf(box.Column) + WidthOf(box.Column), box.StubAt) : change > 0 ? (LeftOf(box.Column) + WidthOf(box.Column), box.Y + box.Height - Pad(box, OutSlots(box)) - (Slot(thickness) / 2)) : (LeftOf(box.Column) - stub, box.Y + Pad(box, InSlots(box)) + (thickness / 2));
            bands.Add(new(BandKind.Balance, $"M{At(x, y)}{(narrow ? "v" : "h")}{stub}", false, thickness, x, y, "", (change > 0, planned is null) switch
            {
                (true, true) => $"Left in {box.End.Name}",
                (false, true) => $"From {box.End.Name}'s balance",
                (true, false) => $"Planned to stay in {box.End.Name}",
                _ => $"Planned to come from {box.End.Name}'s balance",
            }, MoneyText.Format(Math.Abs(change)) + (planned is not null ? "" : change > 0 ? ", added to its balance" : ", more went out than came in"), null));
        }

        // No arrowhead is under an amount.
        if (both && !narrow) bands = [.. bands.Select(b => b with { Arrows = [.. b.Arrows.Where(a => !bands.Any(l => l.Label.Length > 0 && IsUnder(a, l)))] })];

        if (narrow) return new(height, LeftOf(last) + WidthOf(last) + (nodes.Values.Any(n => n.Column == last && n.Side == FlowSide.Box && Change(n.End) > 0) ? NarrowStub : 0), [.. nodes.Values.Select(Draw)], bands, notes);
        return new(LeftOf(last) + BarWidth + endWidth, height, [.. nodes.Values.Select(Draw)], bands, notes);

        IEnumerable<Flow> InOrder() => flows.OrderByDescending(f => f.Cents).ThenBy(f => f.First.Name, StringComparer.Ordinal).ThenBy(f => f.Second.Name, StringComparer.Ordinal).ThenBy(f => f.IsBack);
        long In(End end) => flows.Where(f => f.To == end).Sum(f => f.Cents);
        long Out(End end) => flows.Where(f => f.From == end).Sum(f => f.Cents);
        // What isn't an account money goes through can be both a source and an ending, each with its own.
        long There(Node node) => flows.Where(f => !f.IsBack && (node.Side == FlowSide.Source ? f.First : f.Second) == node.End).Sum(f => f.Cents);
        long Back(Node node) => flows.Where(f => f.IsBack && (node.Side == FlowSide.Source ? f.First : f.Second) == node.End).Sum(f => f.Cents);
        long Change(End box) => In(box) - Out(box);
        double DrawnOn(Node node) => node.Side == FlowSide.Box && Change(node.End) < 0 ? Scale(-Change(node.End)) + 1 : 0;
        // Beside each that leaves is its amount, unless it is narrow.
        double Slot(double thickness) => narrow ? thickness + 1 : Math.Max(SlotLeast, thickness);
        double RightSlot(Piece piece) => piece.IsBack ? Math.Max(narrow ? 0 : LaneLeast, piece.Thickness) + 2 : Slot(piece.Thickness);
        double LeftSlot(Piece piece) => piece.IsBack ? Slot(piece.Thickness) + 1 : Math.Max(both && !narrow ? LaneLeast : 0, piece.Thickness) + 1;
        double InSlots(Node node) => node.In.Sum(LeftSlot) + DrawnOn(node);
        double OutSlots(Node node) => node.Out.Sum(RightSlot) + (node.Side == FlowSide.Box && Change(node.End) > 0 ? Slot(Scale(Change(node.End))) : 0);
        string At(double along, double across) => narrow ? Invariant($"{across:0.#} {along:0.#}") : Invariant($"{along:0.#} {across:0.#}");
        static double Pad(Node node, double used) => (node.Height - used) / 2;

        int StepOf(End box)
        {
            if (steps.TryGetValue(box, out var known)) return known;
            return steps[box] = 1 + flows.Where(f => f.Second == box && paysOn.Contains(f.First)).Select(f => StepOf(f.First)).DefaultIfEmpty(0).Max();
        }

        // One that other accounts paid into, and that pays none itself, is the last of the accounts: only what was spent from it is further on. One that passes money on to another account stays where it is.
        int ColumnOf(End box) => flows.Any(f => f.Second == box && paysOn.Contains(f.First)) && flows.All(f => f.First != box || IsOutside(f.Second)) ? last - 1 : StepOf(box);

        Node NodeOf(End end, bool isFirst)
        {
            var side = paysOn.Contains(end) ? FlowSide.Box : isFirst ? FlowSide.Source : FlowSide.Ending;
            if (!nodes.TryGetValue((end, side), out var node)) nodes[(end, side)] = node = new(end, side, side switch { FlowSide.Box => ColumnOf(end), FlowSide.Source => 0, _ => last });
            return node;
        }

        // What leaves is in the order of where it goes, so that bands from one box don't cross. A change in balance is at the top coming in and at the bottom going out;
        // both ways, what was left is instead between what goes up and what goes down, where nothing bends over it.
        void Ports(Node node)
        {
            var y = node.Y + Pad(node, node.IsBend ? node.Height : OutSlots(node));
            var isStubNext = both && node.Side == FlowSide.Box && !node.IsBend && Change(node.End) > 0;
            foreach (var piece in node.Out.OrderBy(p => p.To.Middle).ThenBy(p => p.IsBack))
            {
                if (isStubNext && piece.To.Middle > node.Middle) Stub();
                var slot = node.IsBend ? node.Height : RightSlot(piece);
                piece.FromY = y + (slot / 2);
                y += slot;
            }

            if (isStubNext) Stub();
            y = node.Y + (node.IsBend ? 0 : Pad(node, InSlots(node)) + DrawnOn(node));
            foreach (var piece in node.In.OrderBy(p => p.From.Middle).ThenBy(p => p.IsBack))
            {
                piece.ToY = y + ((node.IsBend ? node.Height : LeftSlot(piece) - 1) / 2);
                y += LeftSlot(piece);
            }

            void Stub()
            {
                var slot = Slot(Scale(Change(node.End)));
                node.StubAt = y + (slot / 2);
                y += slot;
                isStubNext = false;
            }
        }

        // Room after a column for the amounts beside what leaves its boxes, and both ways for those of what comes back to it too, whether or not they are level.
        double GapAfter(int column)
        {
            var pieces = ways.SelectMany(w => w.Pieces.Select(p => (Piece: p, w.Flow))).Where(p => p.Piece.From.Column == column).ToList();
            if (!isTight && !pieces.Any(p => p.Flow.IsBack)) return gap;
            var there = pieces.Where(p => !p.Flow.IsBack && !p.Piece.From.IsBend).Select(p => (Wide: Wide(p.Flow), Y: p.Piece.FromY)).ToList();
            var back = pieces.Where(p => p.Flow.IsBack && !p.Piece.To.IsBend).Select(p => (Wide: Wide(p.Flow), Y: p.Piece.ToY)).ToList();
            var level = there.SelectMany(t => back.Where(b => Math.Abs(b.Y - t.Y) < LineHeight).Select(b => t.Wide + b.Wide + 16)).DefaultIfEmpty(0).Max();
            if (isTight) return Math.Max(fit == Fit.Closest ? GapClosest : GapTight, Math.Max(level, there.Select(l => l.Wide + (fit == Fit.Closest ? 10 : 16)).Concat(back.Select(l => l.Wide + 36)).DefaultIfEmpty(0).Max()));
            // With few columns there is room to spare for more of a way back's arrowheads.
            return Math.Max(gap, Math.Max(level, there.Concat(back).Select(l => l.Wide + (last > 4 ? 24 : 56)).DefaultIfEmpty(0).Max()));

            double Wide(Flow each) => LabelOf(each).Length * AmountLetter;
        }

        string LabelOf(Flow each)
        {
            var dues = DuesOf(each);
            var look = PlannedView.Look(dues);
            if (each.IsBack && fit == Fit.Closest) return "";
            // Beside a source that has only this one, the amount is there already.
            if (!each.IsBack && !paysOn.Contains(each.From) && look != BandLook.NotSeen && nodes[(each.From, FlowSide.Source)].Out.Count <= 1) return "";
            return MoneyText.Format(each.Cents) + (each.IsBack ? " back" : "") + (look != BandLook.NotSeen ? "" : dues.Count == 1 ? " not seen" : $", {PlannedView.Words(dues).ToLowerInvariant()}");
        }

        // Its middle, from the first to the second, in points close enough to be straight between.
        List<(double Along, double Across)> Middle(IEnumerable<Piece> pieces) => [.. pieces.SelectMany(p =>
        {
            var (start, stop) = (LeftOf(p.From.Column) + WidthOf(p.From.Column), LeftOf(p.To.Column));
            var middle = (start + stop) / 2;
            return Enumerable.Range(0, 25).Select(i => i / 24.0).Select(t => (Curve(start, middle, middle, stop, t), Curve(p.FromY, p.FromY, p.ToY, p.ToY, t)));
        })];

        static double Curve(double a, double b, double c, double d, double t) => ((1 - t) * (1 - t) * (1 - t) * a) + (3 * (1 - t) * (1 - t) * t * b) + (3 * (1 - t) * t * t * c) + (t * t * t * d);

        // What goes on has its arrowhead where it arrives. What comes back has them all the way, the one where it arrives first.
        List<FlowArrow> Arrows(List<Piece> pieces, double thickness, bool isBack)
        {
            var points = Middle(pieces);
            if (isBack) points.Reverse();
            var length = new double[points.Count];
            for (var i = 1; i < points.Count; i++) length[i] = length[i - 1] + Math.Sqrt(Math.Pow(points[i].Along - points[i - 1].Along, 2) + Math.Pow(points[i].Across - points[i - 1].Across, 2));
            var (arrows, half) = (new List<FlowArrow>(), Math.Clamp((thickness / 2) - 2.5, 3.5, 7));
            for (var at = length[^1] - 4; at > 8; at -= ArrowsApart)
            {
                var i = Math.Max(1, Array.FindIndex(length, l => l >= at));
                var (a, b, share) = (points[i - 1], points[i], (at - length[i - 1]) / (length[i] - length[i - 1]));
                var (along, across) = (a.Along + (share * (b.Along - a.Along)), a.Across + (share * (b.Across - a.Across)));
                arrows.Add(narrow ? new(across, along, Math.Atan2(b.Along - a.Along, b.Across - a.Across) * 180 / Math.PI, half) : new(along, across, Math.Atan2(b.Across - a.Across, b.Along - a.Along) * 180 / Math.PI, half));
                if (!isBack) break;
            }

            return arrows;
        }

        static bool IsUnder(FlowArrow arrow, FlowBand label)
        {
            var wide = label.Label.Length * AmountLetter;
            var left = label.LabelX - (label.LabelAnchor switch { "end" => wide, _ => 0 });
            return arrow.X + arrow.Half > left - 2 && arrow.X - arrow.Half < left + wide + 2 && arrow.Y + arrow.Half > label.LabelY - 8 && arrow.Y - arrow.Half < label.LabelY + 7;
        }

        // How far down a row of the narrow one goes: a name, an amount, and room for a finger.
        double DeepOf(List<Node> row) => Math.Max(Finger, row.Where(n => !n.IsBend).Select(n => ((Words(n).Count + Drawn(n).Length) * LineHeight) + 12).DefaultIfEmpty(0).Max());
        IReadOnlyList<string> Words(Node node) => narrow ? Wrap(NameOf(node), 14, most: 3) : Wrap(NameOf(node), isTight ? 13 : node.Side == FlowSide.Ending ? 22 : 17);

        // Gives each node of the narrow one its row, from the top: under all that pays into it, and as soon as there is room beside what only passes. Says which is the last.
        int Rows()
        {
            foreach (var each in InOrder()) (NodeOf(each.First, isFirst: true).Column, NodeOf(each.Second, isFirst: false).Column) = (-1, -1);
            var ways = flows.Select(f => (From: NodeOf(f.First, isFirst: true), To: NodeOf(f.Second, isFirst: false), Thickness: Scale(f.Cents))).ToList();
            foreach (var node in nodes.Values)
            {
                var (into, outOf) = (ways.Where(w => w.To == node).Sum(w => w.Thickness + (both ? 2 : 1)), ways.Where(w => w.From == node).Sum(w => w.Thickness + (both ? 2 : 1)));
                var change = node.Side == FlowSide.Box && Change(node.End) != 0 ? Scale(Math.Abs(Change(node.End))) + 1 : 0;
                node.Height = Math.Max((Words(node).Concat(Drawn(node)).Max(l => l.Length) * Letter) + (node.Side == FlowSide.Box ? 12 : 4), Math.Max(into, outOf) + change);
            }

            var waiting = nodes.Values.OrderBy(n => n.Side).ThenByDescending(n => ways.Where(w => w.To == n || w.From == n).Sum(w => w.Thickness)).ToList();
            for (var row = 0; ; row++)
            {
                var ready = waiting.Where(n => ways.All(w => w.To != n || w.From.Column >= 0)).ToList();
                var chosen = new List<Node>();
                foreach (var node in ready) if (Across([.. chosen, node]) <= NarrowWidth) chosen.Add(node);
                if (chosen.Count == 0) chosen.Add(ready.MinBy(n => Across([n]))!);
                // Those of a row are under what is above it, so they get it only once all are chosen.
                foreach (var node in chosen) node.Column = row;
                waiting.RemoveAll(chosen.Contains);
                if (waiting.Count == 0) return row;
            }

            // What a row of these takes, with what passes it. Whatever their order is, they aren't further apart than this.
            double Across(List<Node> row)
            {
                var passing = ways.Where(w => w.From.Column >= 0 && w.To.Column < 0 && !row.Contains(w.To)).ToList();
                var spaces = row.Count + passing.Count - 1;
                var wide = Math.Min(spaces, 2 * row.Count);
                return row.Sum(n => n.Height) + passing.Sum(p => p.Thickness) + (wide * BoxesApart) + ((spaces - wide) * BandsApart);
            }
        }

        // What the narrow one has under a name. The rest is told on a touch.
        string[] Drawn(Node node)
        {
            if (node.Side != FlowSide.Box) return [MoneyText.Format(There(node)), .. Back(node) is > 0 and var back ? [$"{MoneyText.Format(back)} back"] : Array.Empty<string>()];
            var (into, outOf) = Moved(node.End);
            if (!both || into == 0) return [into > 0 ? $"In {MoneyText.Format(into)}" : $"Out {MoneyText.Format(outOf)}"];
            // There is no room beside a band for its amount, so what goes back is said by the box it leaves.
            var goesBack = GoesBack(node);
            return [$"In {MoneyText.Format(into)}", .. goesBack == outOf ? Array.Empty<string>() : [$"Out {MoneyText.Format(outOf)}"], .. BackFrom(node)];
        }

        // As the table under the picture has it: both ways, with what was given back.
        (long In, long Out) Moved(End box) => (In(box) + givenBack.GetValueOrDefault(box), Out(box) + givenBack.GetValueOrDefault(box));

        // What the title says too can be left out of a box that has little room.
        string[] Amounts(Node node)
        {
            if (!isTight || node.Side != FlowSide.Box) return Every(node);
            return [.. Change(node.End) == 0 ? Every(node)[..2] : Every(node), .. fit == Fit.Closest ? BackFrom(node) : []];
        }

        long GoesBack(Node box) => flows.Where(f => f.IsBack && f.From == box.End).Sum(f => f.Cents);

        // What goes back from a box to one other or two, each on its own line, the most first; to more, all of it.
        IEnumerable<string> BackFrom(Node box)
        {
            var each = flows.Where(f => f.IsBack && f.From == box.End).Select(f => f.Cents).OrderDescending().ToList();
            return (each.Count > 2 ? [each.Sum()] : each).Select(c => $"{MoneyText.Format(c)} back");
        }

        string[] Every(Node node)
        {
            var (into, outOf) = Moved(node.End);
            var (there, back) = (There(node), Back(node));
            var account = flow.Accounts.FirstOrDefault(a => a.AccountId == node.End.AccountId?.ToString());
            return node.Side switch
            {
                FlowSide.Box => [$"In {MoneyText.Format(into)}", $"Out {MoneyText.Format(outOf)}", into == outOf ? planned is null ? "All of it went on" : "All of it goes on" : account?.Kind.IsDebt() == true ? $"Owing {MoneyText.Format(outOf - into, plus: true)}" : into > outOf ? $"{(planned is null ? "Left" : "Leaves")} {MoneyText.Format(into - outOf)}" : $"{(planned is null ? "Drew" : "Draws")} {MoneyText.Format(outOf - into)}"],
                FlowSide.Source when back > 0 => [MoneyText.Format(there), $"{MoneyText.Format(back)} went back"],
                FlowSide.Source => [MoneyText.Format(there)],
                _ when back > 0 => [$"{MoneyText.Format(there)} there", $"{MoneyText.Format(back)} back", .. planned is null && node.End.Kind == FlowEndKind.Account && account is not null && there > back ? [$"{MoneyText.Format(there - back)}{(account.Kind.IsLoan() ? " repaid" : " left there")}"] : Array.Empty<string>()],
                _ when planned is not null => [MoneyText.Format(there)],
                _ => [MoneyText.Format(there) + (node.End.Kind switch { FlowEndKind.Spending => " spent", FlowEndKind.ValuedAccount => " put in", FlowEndKind.Account when account?.Kind.IsLoan() == true => " repaid", FlowEndKind.Account => " left there", _ => "" })],
            };
        }

        List<Occurrence> DuesOf(Flow each) => planned is null ? [] : [.. planned.Where(p => each.Movements.Contains(p.Movement)).SelectMany(p => p.Dues)];

        string NameOf(Node node) => Name(node.End, node.Side == FlowSide.Source);

        FlowNode Draw(Node node)
        {
            var name = NameOf(node);
            var account = flow.Accounts.FirstOrDefault(a => a.AccountId == node.End.AccountId?.ToString());
            var amounts = Amounts(node);
            var told = Every(node).ToList();
            if (both && node.Side == FlowSide.Box)
            {
                if (givenBack.GetValueOrDefault(node.End) is > 0 and var refunds) told.Add($"{MoneyText.Format(refunds)} of both was refunds, drawn as less spent");
                if (among > 0 && node.End.AccountId == Guid.Empty) told.Add($"Without {MoneyText.Format(among)} that moved among them");
            }

            var kind = node.Side switch { FlowSide.Source => BandKind.In, FlowSide.Ending when node.End.Kind == FlowEndKind.Account && account?.Kind.IsDebt() == false => BandKind.Balance, _ => IsOutside(node.End) ? BandKind.Out : BandKind.Between };
            var href = account is null ? null : planned is null ? CardLink(account.AccountId) : PlannedList;
            return narrow
                ? new(node.Side, kind, node.Y, LeftOf(node.Column), node.Height, WidthOf(node.Column), Words(node), Drawn(node), name, told, href)
                : new(node.Side, kind, LeftOf(node.Column), node.Y, WidthOf(node.Column), node.Height, Words(node), amounts, name, told, href);
        }

        // What a card's payments were for may be from another time, so its line says it and no list of the period's transactions would.
        string? Link(End from, End to, Flow each) => planned is not null ? PlannedList : (ExactCard(from) ?? (IsOutside(from) ? ExactCard(to) : null)) is { } card ? CardLink(card) : each.Movements is [var only]
            ? FlowText.Transactions(flow, only.From.Kind == FlowEndKind.Account ? only.From.AccountId : only.To.AccountId, only)
            : from.Kind == FlowEndKind.Account && from.AccountId != Guid.Empty ? FlowText.Transactions(flow, $"{from.AccountId}")
            : to.Kind == FlowEndKind.Account && to.AccountId != Guid.Empty ? FlowText.Transactions(flow, $"{to.AccountId}") : null;

        string? ExactCard(End end) => end.Kind == FlowEndKind.Account ? flow.Followed?.Cards.FirstOrDefault(c => c.Exact && c.AccountId == $"{end.AccountId}")?.AccountId : null;

        string Told(Flow each)
        {
            var (count, first, until) = (new FlowMovement(each.Movements[0]) { Count = each.Movements.Sum(m => m.Count) }, each.Movements.Min(m => m.FirstDate.ToDay()), each.Movements.Max(m => m.LastDate.ToDay()));
            var there = each.Movements.Sum(m => m.AmountCents);
            var back = flow.Movements.Where(m => each.Movements.Any(e => e.From.Equals(m.To) && e.To.Equals(m.From))).Sum(m => m.AmountCents);
            var why = there == each.Cents ? "" : there - back == each.Cents ? $", {MoneyText.Format(there)} there and {MoneyText.Format(back)} back" : $", {MoneyText.Format(there)} less what came back";
            // Both ways, the lane beside it has the rest. Of accounts drawn as one, each lane is what went to or came from any of them.
            var other = flows.FirstOrDefault(f => f.From == each.To && f.To == each.From);
            var rest = !both ? "" : each.IsBack ? " back" : other is null ? "" : $", and {MoneyText.Format(other.Cents)} came back";
            var any = !both || (each.From.AccountId != Guid.Empty && each.To.AccountId != Guid.Empty) ? "" : each.From.AccountId == Guid.Empty ? $". All that any of the {each.From.Name} sent there" : $". All that went to any of the {each.To.Name}";
            var round = !each.IsBack || other is not null ? null : flow.Loops.FirstOrDefault(l => l.AccountIds.Count > 2 && l.AccountIds.All(id => NameOfAccount(id) is not null) && l.AccountIds.Zip(l.AccountIds.Skip(1).Append(l.AccountIds[0])).Any(s => s.First == $"{each.From.AccountId}" && s.Second == $"{each.To.AccountId}"));
            var circle = round is null ? "" : $". {MoneyText.Format(round.AmountCents)} went round {string.Join(" → ", RoundFrom(round, $"{each.To.AccountId}"))}";
            return $"{(planned is null ? "" : "Planned ")}{MoneyText.Format(each.Cents)}{why}{rest}, {FlowText.Count(flow, count)}, {FlowText.Days(first, until)}{circle}{any}{(planned is null ? "" : $". {PlannedView.Words(DuesOf(each))}")}";
        }

        // The circle's accounts from this one and back to it.
        IEnumerable<string> RoundFrom(FlowLoop loop, string first)
        {
            var at = loop.AccountIds.IndexOf(first);
            return loop.AccountIds.Skip(at).Concat(loop.AccountIds.Take(at + 1)).Select(id => NameOfAccount(id)!);
        }

        // Null for one that nothing here went to or came from: the account followed can be on part of a circle only.
        string? NameOfAccount(string id) => flow.Movements.SelectMany(m => new[] { m.From, m.To }).FirstOrDefault(e => e.AccountId == id)?.Name;
    }

    /// <summary>Where the planned payments are told one by one.</summary>
    private const string PlannedList = "#planned";

    /// <summary>The id of an account's own figures on the page.</summary>
    public static string CardId(string accountId) => "flow-" + accountId;

    /// <summary>To an account's figures from the same page. They are inside its line, which a browser opens to show what a link leads to.</summary>
    public static string CardLink(string accountId) => $"#{CardId(accountId)}-sums";

    private static bool IsOutside(End end) => end.Kind is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.NotSorted or FlowEndKind.NotMatched;

    private static string Name(End end, bool from) => FlowText.End(new() { Kind = end.Kind, Name = end.Name }, from);

    /// <summary>What there is to draw, with the least of what there is too much of made one. Between a box and what is outside it is always one way only: a refund is less spent.</summary>
    private static Gathered Gather(GetFlowResponse flow, Limits limits, List<string> notes, bool both)
    {
        // One that isn't on the way of the account followed is told apart by where it stands: money can have come from it and gone to it.
        var ids = flow.Followed?.AccountIds.ToHashSet();
        bool IsOnTheWay(End end) => ids is null || ids.Contains($"{end.AccountId}");
        End EndOf(FlowEnd end) => new(both && end.Kind == FlowEndKind.OtherAccount ? FlowEndKind.Account : end.Kind, Guid.TryParse(end.AccountId, out var id) ? id : null, end.Name);
        var read = flow.Movements.Select(m => (From: EndOf(m.From), To: EndOf(m.To), Movement: m)).Where(m => m.From != m.To).ToList();
        var ends = read.Select(m => (m.From, m.To)).ToHashSet();
        var seen = read.Select(m => (m.From, m.To, m.Movement, Cents: both && !IsRefund(m.From, m.To) ? m.Movement.AmountCents : m.Movement.OneWayCents)).Where(m => m.Cents > 0).ToList();
        var passed = seen.Where(m => m.From.Kind == FlowEndKind.Account && (!both || IsOnTheWay(m.From))).Select(m => m.From).ToHashSet();
        var onwards = seen.Where(m => m.Movement.OneWayCents > 0).Select(m => (m.From, m.To)).ToHashSet();
        // Which of two is first: by where the difference went, and where there is none the box. Two boxes are put in order once the small ones are one.
        var moved = seen.Select(m => IsBack(m.From, m.To) ? (First: m.To, Second: m.From, IsBack: true, m.Movement, m.Cents) : (First: m.From, Second: m.To, IsBack: false, m.Movement, m.Cents)).ToList();
        var renamed = new Dictionary<(End End, FlowSide Side), End>();

        Fold(FlowSide.Ending, e => e.Kind == FlowEndKind.Spending, limits.Spending, n => new(FlowEndKind.Spending, Name: limits == Roomy ? $"Other spending, {n} groups" : $"{n} other kinds of spending"));
        Fold(FlowSide.Source, e => e.Kind is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.OtherAccount or FlowEndKind.Account, limits.Sources, n => new(FlowEndKind.Income, Name: $"{n} other sources"));
        Fold(FlowSide.Ending, e => e.Kind is FlowEndKind.Account or FlowEndKind.ValuedAccount, limits.Kept, n => new(FlowEndKind.ValuedAccount, Guid.Empty, $"{n} other accounts"));
        var others = Fold(FlowSide.Box, e => e.Kind == FlowEndKind.Account, limits.Boxes, n => new(FlowEndKind.Account, Guid.Empty, $"{n} other accounts"));
        if (others > 0)
        {
            notes.Add($"The {others} accounts with the least moving through them are drawn as one, without what moved among them{(both ? "" : ", or what went there and came back")}. Each has its own figures below.");
        }

        var now = moved.Select(m => (First: Now(m.First, isFirst: true), Second: Now(m.Second, isFirst: false), m.IsBack, m.Movement, m.Cents)).ToList();
        var gathered = now.Where(m => m.First != m.Second).GroupBy(m => (m.First, m.Second, m.IsBack)).ToDictionary(g => g.Key, g => new Flow(g.Key.First, g.Key.Second, g.Key.IsBack, g.Sum(m => m.Cents), [.. g.Select(m => m.Movement)]));
        var boxes = gathered.Values.Where(f => f.From.Kind == FlowEndKind.Account && (f.From.AccountId == Guid.Empty || passed.Contains(f.From))).Select(f => f.From).ToHashSet();
        // Making one of several accounts can close a loop that none of them was in.
        var left = now.Where(m => m.First != m.Second && !m.IsBack).GroupBy(m => (m.First, m.Second)).ToDictionary(g => g.Key, g => g.Sum(m => m.Movement.OneWayCents));
        if (others > 0) MoneyFlow.TakeOffLoops(left);
        if (!both) return new([.. left.Where(l => l.Value > 0).Select(l => gathered[(l.Key.First, l.Key.Second, false)] with { Cents = l.Value })], left.Where(l => l.Value > 0 && l.Key.First.Kind == FlowEndKind.Account).Select(l => l.Key.First).ToHashSet(), new Dictionary<End, long>(), 0);

        var givenBack = read.Where(m => IsRefund(m.From, m.To) && passed.Contains(m.To)).GroupBy(m => Now(m.To, isFirst: false)).ToDictionary(g => g.Key, g => g.Sum(m => m.Movement.AmountCents - m.Movement.OneWayCents));
        return new(InOrder(gathered.Values, boxes, left.Where(l => l.Value > 0).Select(l => l.Key)), boxes, givenBack, now.Where(m => m.First == m.Second).Sum(m => m.Cents));

        // Bought and given back, or the other way about, between the same two.
        bool IsRefund(End from, End to) => !(IsKept(from) && IsKept(to)) && ends.Contains((to, from));
        // What can come back and is known to be the same household's: from an account to an account.
        static bool IsKept(End end) => end.Kind is FlowEndKind.Account or FlowEndKind.ValuedAccount;
        bool IsBack(End from, End to) => both && IsKept(from) && IsKept(to) && !(passed.Contains(from) && passed.Contains(to)) && !onwards.Contains((from, to)) && (onwards.Contains((to, from)) || passed.Contains(to));
        FlowSide SideOf(End end, bool isFirst) => passed.Contains(end) ? FlowSide.Box : isFirst ? FlowSide.Source : FlowSide.Ending;
        End Now(End end, bool isFirst) => renamed.GetValueOrDefault((end, SideOf(end, isFirst)), end);

        int Fold(FlowSide side, Func<End, bool> which, int most, Func<int, End> into)
        {
            var sizes = moved.SelectMany(m => new[] { (End: m.First, Side: SideOf(m.First, true), m.Cents), (End: m.Second, Side: SideOf(m.Second, false), m.Cents) })
                .Where(x => x.Side == side && which(x.End)).GroupBy(x => x.End).OrderByDescending(g => g.Sum(x => x.Cents)).ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Key).ToList();
            if (sizes.Count <= most) return 0;
            var rest = sizes.Skip(most - 1).ToList();
            foreach (var end in rest) renamed[(end, side)] = into(rest.Count);
            return rest.Count;
        }
    }

    /// <summary>
    /// Says which way between two boxes is on and which is back. The way that is on in the net picture stays so. What went round in full isn't there:
    /// it is on from the account nearer to where money came in, and back where that would close a circle.
    /// </summary>
    private static List<Flow> InOrder(IReadOnlyCollection<Flow> flows, HashSet<End> boxes, IEnumerable<(End, End)> onwards)
    {
        var between = flows.Where(f => boxes.Contains(f.First) && boxes.Contains(f.Second)).ToList();
        var on = onwards.Where(o => boxes.Contains(o.Item1) && boxes.Contains(o.Item2)).ToHashSet();
        var ranks = new Dictionary<End, int>();
        foreach (var start in boxes.OrderByDescending(b => flows.Where(f => f.To == b && !boxes.Contains(f.From)).Sum(f => f.Cents)).ThenByDescending(b => flows.Where(f => f.From == b).Sum(f => f.Cents)).ThenBy(b => b.Name, StringComparer.Ordinal).ThenBy(b => b.AccountId))
        {
            var queue = new Queue<End>([start]);
            while (queue.TryDequeue(out var at))
            {
                if (!ranks.TryAdd(at, ranks.Count)) continue;
                foreach (var next in between.Where(f => f.From == at).OrderByDescending(f => f.Cents).ThenBy(f => f.To.Name, StringComparer.Ordinal).ThenBy(f => f.To.AccountId)) queue.Enqueue(next.To);
            }
        }

        foreach (var (first, second) in between.Select(f => ranks[f.First] < ranks[f.Second] ? (f.First, f.Second) : (f.Second, f.First)).Distinct().OrderBy(p => ranks[p.Item1]).ThenBy(p => ranks[p.Item2]))
        {
            if (!on.Contains((first, second)) && !on.Contains((second, first))) on.Add(Leads(second, first) ? (second, first) : (first, second));
        }

        return [.. flows.Select(f => between.Contains(f) && !on.Contains((f.First, f.Second)) ? f with { First = f.Second, Second = f.First, IsBack = true } : f)];

        bool Leads(End from, End to)
        {
            var (reached, queue) = (new HashSet<End> { from }, new Queue<End>([from]));
            while (queue.TryDequeue(out var at)) foreach (var (_, next) in on.Where(o => o.Item1 == at)) if (reached.Add(next)) queue.Enqueue(next);
            return reached.Contains(to);
        }
    }

    /// <summary>For both ways: moves the ways back to the outer edge, the one that passes most the furthest out, and then changes neighbours about while fewer bands cross.</summary>
    /// <param name="outermost">Where each way back that is to be at the edge passes a column.</param>
    private static void Untangle(List<List<Node>> columns, List<List<Node>> outermost)
    {
        foreach (var bends in outermost.Where(b => b.Count > 0).OrderBy(b => b.Count))
        {
            Put(bends, isLast: false);
            var first = Crossed(columns);
            Put(bends, isLast: true);
            if (first < Crossed(columns)) Put(bends, isLast: false);
        }

        var (kept, fewest) = (outermost.SelectMany(b => b).ToHashSet(), Crossed(columns));
        for (var (turn, isBetter) = (0, true); isBetter && turn < 10; turn++)
        {
            isBetter = false;
            foreach (var column in columns)
            {
                for (var i = 1; i < column.Count; i++)
                {
                    if (kept.Contains(column[i - 1]) || kept.Contains(column[i])) continue;
                    (column[i - 1], column[i]) = (column[i], column[i - 1]);
                    var crossed = Crossed(columns);
                    if (crossed < fewest - 0.001) (fewest, isBetter) = (crossed, true);
                    else (column[i - 1], column[i]) = (column[i], column[i - 1]);
                }
            }
        }

        void Put(List<Node> bends, bool isLast)
        {
            foreach (var bend in bends)
            {
                var column = columns.Single(c => c.Contains(bend));
                column.Remove(bend);
                column.Insert(isLast ? column.Count : 0, bend);
            }
        }
    }

    // A thick band crossed is worse than a thin one.
    private static double Crossed(List<List<Node>> columns)
    {
        var total = 0.0;
        for (var i = 1; i < columns.Count; i++)
        {
            var left = columns[i - 1].Index().ToDictionary(n => n.Item, n => n.Index);
            var pieces = columns[i].SelectMany((n, to) => n.In.Select(p => (From: left[p.From], To: to, p.Thickness))).ToList();
            for (var a = 0; a < pieces.Count; a++)
                for (var b = a + 1; b < pieces.Count; b++)
                    if ((pieces[a].From - pieces[b].From) * (pieces[a].To - pieces[b].To) < 0) total += 1 + Math.Min(pieces[a].Thickness, pieces[b].Thickness);
        }

        return total;
    }

    /// <summary>Puts each column in the order of what it is joined to, back and forth, and keeps the order in which the fewest bands cross.</summary>
    private static void Order(List<List<Node>> columns)
    {
        foreach (var column in columns) column.Sort((a, b) => Size(b).CompareTo(Size(a)));
        var (best, fewest) = (columns.Select(c => c.ToList()).ToList(), double.MaxValue);
        for (var sweep = 0; sweep < 16; sweep++)
        {
            var forwards = sweep % 2 == 0;
            foreach (var column in forwards ? columns.Skip(1) : columns.AsEnumerable().Reverse().Skip(1))
            {
                var places = columns.SelectMany(c => c.Select((n, i) => (n, At: (i + 0.5) / c.Count))).ToDictionary(x => x.n, x => x.At);
                var wanted = column.ToDictionary(n => n, n =>
                {
                    var joined = forwards ? n.In.Select(p => (Node: p.From, p.Thickness)) : n.Out.Select(p => (Node: p.To, p.Thickness));
                    var all = joined.ToList();
                    return all.Count == 0 ? places[n] : all.Sum(j => places[j.Node] * j.Thickness) / all.Sum(j => j.Thickness);
                });
                var sorted = column.OrderBy(n => wanted[n]).ToList();
                column.Clear();
                column.AddRange(sorted);
            }

            var crossed = Crossed(columns);
            if (crossed >= fewest) continue;
            (best, fewest) = ([.. columns.Select(c => c.ToList())], crossed);
        }

        for (var i = 0; i < columns.Count; i++) columns[i] = best[i];

        static double Size(Node node) => Math.Max(node.In.Sum(p => p.Thickness), node.Out.Sum(p => p.Thickness));
    }

    /// <summary>Moves each node towards what it is joined to, keeping its column's order and the space between. Gives the picture's height.</summary>
    private static double Place(List<List<Node>> columns, Func<Node, Node, double> apart, double least = 0)
    {
        var after = columns.SelectMany(c => c.Zip(c.Skip(1))).ToDictionary(p => p.First, p => apart(p.First, p.Second));
        var before = columns.SelectMany(c => c.Zip(c.Skip(1))).ToDictionary(p => p.Second, p => after[p.First]);
        var height = Math.Max(least, columns.Max(Whole));
        foreach (var column in columns)
        {
            var y = (height - Whole(column)) / 2;
            foreach (var node in column)
            {
                node.Y = y;
                y += node.Height + after.GetValueOrDefault(node);
            }
        }

        for (var turn = 0; turn < 40; turn++)
        {
            foreach (var column in turn % 2 == 0 ? columns : columns.AsEnumerable().Reverse())
            {
                foreach (var node in column)
                {
                    var joined = node.In.Select(p => (p.From.Middle, p.Thickness)).Concat(node.Out.Select(p => (p.To.Middle, p.Thickness))).ToList();
                    if (joined.Count > 0) node.Y = (joined.Sum(j => j.Middle * j.Thickness) / joined.Sum(j => j.Thickness)) - (node.Height / 2);
                }

                var top = 0.0;
                foreach (var node in column)
                {
                    node.Y = Math.Max(node.Y, top);
                    top = node.Y + node.Height + after.GetValueOrDefault(node);
                }

                var bottom = height;
                foreach (var node in column.AsEnumerable().Reverse())
                {
                    node.Y = Math.Min(node.Y, bottom - node.Height);
                    bottom = node.Y - before.GetValueOrDefault(node);
                }
            }
        }

        // Each column's money about the middle, so that none hangs in a corner. Moving a whole column changes the order of nothing.
        foreach (var column in columns)
        {
            var weights = column.Select(n => (n.Middle, Size: Math.Max(n.In.Sum(p => p.Thickness), n.Out.Sum(p => p.Thickness)))).ToList();
            var off = (height / 2) - (weights.Sum(w => w.Middle * w.Size) / weights.Sum(w => w.Size));
            off = Math.Clamp(off, Math.Min(0, -column[0].Y), Math.Max(0, height - column[^1].Y - column[^1].Height));
            foreach (var node in column) node.Y += off;
        }

        return height;

        double Whole(List<Node> column) => column.Sum(n => n.Height + after.GetValueOrDefault(n));
    }

    private static double Apart(Node one, Node next) => one.IsBend && next.IsBend ? BandsApart : BoxesApart;

    /// <summary>Two lines at most, or as many as said, cut with an ellipsis: the whole of it is in the tooltip and in the figures below.</summary>
    internal static IReadOnlyList<string> Wrap(string text, int across, int most = 2)
    {
        if (text.Length <= across) return [text];
        var space = text.LastIndexOf(' ', across);
        var (first, rest) = space > 0 ? (text[..space], text[(space + 1)..]) : (text[..across], text[across..]);
        if (most > 2) return [first, .. Wrap(rest, across, most - 1)];
        return [first, rest.Length <= across ? rest : rest[..(across - 1)].TrimEnd() + "…"];
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
