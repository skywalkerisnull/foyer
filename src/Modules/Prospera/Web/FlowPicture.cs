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
public sealed record FlowNode(FlowSide Side, BandKind Kind, double X, double Y, double Width, double Height, IReadOnlyList<string> Lines, IReadOnlyList<string> Amounts, string Title, string? Href);

/// <summary>Money from one node to another, or a stub for a balance that was drawn on or added to.</summary>
/// <param name="Path">As an SVG path: its edge when it is filled, otherwise its middle line.</param>
/// <param name="Label">Its amount; empty for a stub, whose box says it.</param>
/// <param name="Look">Whether it was seen, when it is a planned one.</param>
public sealed record FlowBand(BandKind Kind, string Path, bool IsFilled, double Thickness, double LabelX, double LabelY, string Label, string Title, string? Href, BandLook Look = BandLook.Seen);

/// <summary>
/// The flow picture (a Sankey): where every node and band goes. Money runs left to right, from income through the accounts, in the
/// order it reached them, to where it ended. Each band is as thick as its money, and no thinner than can be seen. What each box
/// took in and what left it are equal, with the change in its balance drawn beside it.
/// </summary>
public sealed record FlowPicture(double Width, double Height, IReadOnlyList<FlowNode> Nodes, IReadOnlyList<FlowBand> Bands, IReadOnlyList<string> Notes)
{
    /// <summary>More accounts than this are drawn as one, the smallest first.</summary>
    public const int MostBoxes = 12;
    /// <summary>More places than these for money to end are drawn as one.</summary>
    public const int MostSpending = 7, MostKept = 9, MostSources = 7;

    private const double NameWidth = 124, BarWidth = 8, BoxWidth = 126, EndWidth = 156, GapLeast = 82, GapPlanned = 118, GapMost = 190, Wide = 950;
    private const double Tall = 330, LineHeight = 15, SlotLeast = 17, Between = 14, Thinnest = 2, Filled = 8, StubLength = 16;

    private sealed class Node(End end, FlowSide side, int column)
    {
        public End End => end;
        public FlowSide Side => side;
        public int Column { get; set; } = column;
        public List<Piece> In { get; } = [];
        public List<Piece> Out { get; } = [];
        public bool IsBend => end is null;
        public double Y { get; set; }
        public double Height { get; set; }
        public double Middle => Y + (Height / 2);
    }

    /// <summary>A band's way from one column to the next.</summary>
    private sealed class Piece(Node from, Node to, double thickness)
    {
        public Node From => from;
        public Node To => to;
        public double Thickness => thickness;
        public double FromY { get; set; }
        public double ToY { get; set; }
    }

    private sealed record Flow(long Cents, IReadOnlyList<FlowMovement> Movements);

    /// <summary>Null when nothing moved, so there is nothing to draw.</summary>
    /// <param name="flow">What to draw.</param>
    /// <param name="planned">When it is what was planned, the same movements with what became of each.</param>
    public static FlowPicture? Of(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned = null)
    {
        var notes = new List<string>();
        var flows = Gather(flow, notes);
        if (flows.Count == 0) return null;

        var paysOn = flows.Keys.Where(k => k.From.Kind == FlowEndKind.Account).Select(k => k.From).ToHashSet();
        var nodes = new Dictionary<(End End, FlowSide Side), Node>();
        var steps = new Dictionary<End, int>();
        var last = paysOn.Select(StepOf).DefaultIfEmpty(0).Max() + 1;
        var ways = new List<(End From, End To, Flow Flow, List<Piece> Pieces)>();
        var most = Math.Max(flows.Where(f => !paysOn.Contains(f.Key.From)).Sum(f => f.Value.Cents), paysOn.GroupBy(StepOf).Select(g => g.Sum(e => Math.Max(In(e), Out(e)))).DefaultIfEmpty(1).Max());
        double Scale(long cents) => Math.Max(Thinnest, cents * Tall / most);

        foreach (var ((from, to), each) in flows.OrderByDescending(f => f.Value.Cents).ThenBy(f => f.Key.From.Name, StringComparer.Ordinal).ThenBy(f => f.Key.To.Name, StringComparer.Ordinal))
        {
            // One that passes a column goes between that column's boxes, never behind one.
            var (at, target, pieces) = (NodeOf(from, isFrom: true), NodeOf(to, isFrom: false), new List<Piece>());
            while (true)
            {
                var next = at.Column + 1 == target.Column ? target : new Node(null!, FlowSide.Box, at.Column + 1) { Height = Scale(each.Cents) };
                pieces.Add(new(at, next, Scale(each.Cents)));
                at.Out.Add(pieces[^1]);
                next.In.Add(pieces[^1]);
                if (next == target) break;
                at = next;
            }

            ways.Add((from, to, each, pieces));
        }

        var columns = nodes.Values.Concat(ways.SelectMany(w => w.Pieces).Select(p => p.To).Where(n => n.IsBend)).GroupBy(n => n.Column).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        foreach (var node in nodes.Values)
        {
            var words = node.Side == FlowSide.Box ? 3 : 1;
            node.Height = Math.Max(((Wrap(NameOf(node), node.Side == FlowSide.Ending ? 22 : 17).Count + words) * LineHeight) + (node.Side == FlowSide.Box ? 12 : 2),
                Math.Max(OutSlots(node), node.In.Sum(p => p.Thickness + 1) + DrawnOn(node)));
        }

        Order(columns);
        var height = Place(columns);
        foreach (var node in columns.SelectMany(c => c)) Ports(node);

        var boxes = last - 1;
        var gap = Math.Clamp((Wide - NameWidth - (2 * BarWidth) - EndWidth - (boxes * BoxWidth)) / (boxes + 1), planned is null ? GapLeast : GapPlanned, GapMost);
        double LeftOf(int column) => column == 0 ? NameWidth : NameWidth + BarWidth + gap + ((column - 1) * (BoxWidth + gap));
        double WidthOf(int column) => column == 0 || column == last ? BarWidth : BoxWidth;

        var bands = new List<FlowBand>();
        foreach (var (from, to, each, pieces) in ways)
        {
            var thickness = pieces[0].Thickness;
            var filled = thickness >= Filled;
            // Drawn round its edge, a thick one is as thick going up as going across, and starts and ends straight.
            var path = filled
                ? $"M{Line(-thickness / 2, false)}L{Line(thickness / 2, true)}Z"
                : $"M{Line(0, false)}";

            var kind = !paysOn.Contains(from) ? BandKind.In : IsOutside(to) ? BandKind.Out : BandKind.Between;
            // Beside a source that has only this one, the amount is there already.
            var dues = DuesOf(each);
            var look = PlannedView.Look(dues);
            var labelled = paysOn.Contains(from) || look == BandLook.NotSeen || nodes[(from, FlowSide.Source)].Out.Count > 1;
            var unseen = look != BandLook.NotSeen ? "" : dues.Count == 1 ? " not seen" : $", {PlannedView.Words(dues).ToLowerInvariant()}";
            bands.Add(new(kind, path, filled, thickness, LeftOf(pieces[0].From.Column) + WidthOf(pieces[0].From.Column) + 4, pieces[0].FromY, labelled ? MoneyText.Format(each.Cents) + unseen : "",
                $"{Name(from, true)} to {Name(to, false)}: {Told(from, to, each)}", Link(from, to, each), look));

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
                    line.Append(Invariant($"{(line.Length == 0 ? "" : "L")}{start.X:0.#} {start.Y:0.#}C{middle:0.#} {start.Y:0.#} {middle:0.#} {stop.Y:0.#} {stop.X:0.#} {stop.Y:0.#}"));
                }

                return line.ToString();
            }
        }

        foreach (var box in nodes.Values.Where(n => n.Side == FlowSide.Box && Change(n.End) != 0))
        {
            var change = Change(box.End);
            var thickness = Scale(Math.Abs(change));
            var (x, y) = change > 0 ? (LeftOf(box.Column) + BoxWidth, box.Y + box.Height - Pad(box, OutSlots(box)) - (Math.Max(SlotLeast, thickness) / 2)) : (LeftOf(box.Column) - StubLength, box.Y + Pad(box, box.In.Sum(p => p.Thickness + 1) + DrawnOn(box)) + (thickness / 2));
            bands.Add(new(BandKind.Balance, Invariant($"M{x:0.#} {y:0.#}h{StubLength}"), false, thickness, x, y, "", (change > 0, planned is null) switch
            {
                (true, true) => $"Left in {box.End.Name}: {MoneyText.Format(change)}, added to its balance",
                (false, true) => $"From {box.End.Name}'s balance: {MoneyText.Format(-change)}, more went out than came in",
                (true, false) => $"Planned to stay in {box.End.Name}: {MoneyText.Format(change)}",
                _ => $"Planned to come from {box.End.Name}'s balance: {MoneyText.Format(-change)}",
            }, null));
        }

        return new(LeftOf(last) + BarWidth + EndWidth, height, [.. nodes.Values.Select(Draw)], bands, notes);

        long In(End end) => flows.Where(f => f.Key.To == end).Sum(f => f.Value.Cents);
        long Out(End end) => flows.Where(f => f.Key.From == end).Sum(f => f.Value.Cents);
        long Change(End box) => In(box) - Out(box);
        double DrawnOn(Node node) => node.Side == FlowSide.Box && Change(node.End) < 0 ? Scale(-Change(node.End)) + 1 : 0;
        double OutSlots(Node node) => node.Out.Sum(p => Math.Max(SlotLeast, p.Thickness)) + (node.Side == FlowSide.Box && Change(node.End) > 0 ? Math.Max(SlotLeast, Scale(Change(node.End))) : 0);
        static double Pad(Node node, double used) => (node.Height - used) / 2;

        int StepOf(End box)
        {
            if (steps.TryGetValue(box, out var known)) return known;
            return steps[box] = 1 + flows.Keys.Where(k => k.To == box && paysOn.Contains(k.From)).Select(k => StepOf(k.From)).DefaultIfEmpty(0).Max();
        }

        Node NodeOf(End end, bool isFrom)
        {
            var side = paysOn.Contains(end) ? FlowSide.Box : isFrom ? FlowSide.Source : FlowSide.Ending;
            if (!nodes.TryGetValue((end, side), out var node)) nodes[(end, side)] = node = new(end, side, side switch { FlowSide.Box => StepOf(end), FlowSide.Source => 0, _ => last });
            return node;
        }

        // What leaves is in the order of where it goes, so that bands from one box don't cross. A change in balance is at the top coming in and at the bottom going out.
        void Ports(Node node)
        {
            var y = node.Y + Pad(node, node.IsBend ? node.Height : OutSlots(node));
            foreach (var piece in node.Out.OrderBy(p => p.To.Middle))
            {
                var slot = node.IsBend ? node.Height : Math.Max(SlotLeast, piece.Thickness);
                piece.FromY = y + (slot / 2);
                y += slot;
            }

            y = node.Y + (node.IsBend ? 0 : Pad(node, node.In.Sum(p => p.Thickness + 1) + DrawnOn(node)) + DrawnOn(node));
            foreach (var piece in node.In.OrderBy(p => p.From.Middle))
            {
                piece.ToY = y + (piece.Thickness / 2);
                y += piece.Thickness + 1;
            }
        }

        List<Occurrence> DuesOf(Flow each) => planned is null ? [] : [.. planned.Where(p => each.Movements.Contains(p.Movement)).SelectMany(p => p.Dues)];

        string NameOf(Node node) => Name(node.End, node.Side == FlowSide.Source);

        FlowNode Draw(Node node)
        {
            var (into, outOf) = (In(node.End), Out(node.End));
            var name = NameOf(node);
            var account = flow.Accounts.FirstOrDefault(a => a.AccountId == node.End.AccountId?.ToString());
            string[] amounts = node.Side switch
            {
                FlowSide.Box => [$"In {MoneyText.Format(into)}", $"Out {MoneyText.Format(outOf)}", into == outOf ? planned is null ? "All of it went on" : "All of it goes on" : account?.Kind.IsDebt() == true ? $"Owing {MoneyText.Format(outOf - into, plus: true)}" : into > outOf ? $"{(planned is null ? "Left" : "Leaves")} {MoneyText.Format(into - outOf)}" : $"{(planned is null ? "Drew" : "Draws")} {MoneyText.Format(outOf - into)}"],
                FlowSide.Source => [MoneyText.Format(outOf)],
                _ when planned is not null => [MoneyText.Format(into)],
                _ => [MoneyText.Format(into) + (node.End.Kind switch { FlowEndKind.Spending => " spent", FlowEndKind.ValuedAccount => " put in", FlowEndKind.Account when account?.Kind.IsLoan() == true => " repaid", FlowEndKind.Account => " left there", _ => "" })],
            };
            return new(node.Side, node.Side switch { FlowSide.Source => BandKind.In, FlowSide.Ending when node.End.Kind == FlowEndKind.Account && account?.Kind.IsDebt() == false => BandKind.Balance, _ => IsOutside(node.End) ? BandKind.Out : BandKind.Between },
                LeftOf(node.Column), node.Y, WidthOf(node.Column), node.Height, Wrap(name, node.Side == FlowSide.Ending ? 22 : 17), amounts, $"{name}: {string.Join(", ", amounts)}",
                account is null ? null : planned is null ? CardLink(account.AccountId) : PlannedList);
        }

        // What a card's payments were for may be from another time, so its line says it and no list of the period's transactions would.
        string? Link(End from, End to, Flow each) => planned is not null ? PlannedList : (ExactCard(from) ?? (IsOutside(from) ? ExactCard(to) : null)) is { } card ? CardLink(card) : each.Movements is [var only]
            ? FlowText.Transactions(flow, only.From.Kind == FlowEndKind.Account ? only.From.AccountId : only.To.AccountId, only)
            : from.Kind == FlowEndKind.Account && from.AccountId != Guid.Empty ? FlowText.Transactions(flow, $"{from.AccountId}")
            : to.Kind == FlowEndKind.Account && to.AccountId != Guid.Empty ? FlowText.Transactions(flow, $"{to.AccountId}") : null;

        string? ExactCard(End end) => end.Kind == FlowEndKind.Account ? flow.Followed?.Cards.FirstOrDefault(c => c.Exact && c.AccountId == $"{end.AccountId}")?.AccountId : null;

        string Told(End from, End to, Flow each)
        {
            var (count, first, until) = (new FlowMovement(each.Movements[0]) { Count = each.Movements.Sum(m => m.Count) }, each.Movements.Min(m => m.FirstDate.ToDay()), each.Movements.Max(m => m.LastDate.ToDay()));
            var there = each.Movements.Sum(m => m.AmountCents);
            var back = flow.Movements.Where(m => each.Movements.Any(e => e.From.Equals(m.To) && e.To.Equals(m.From))).Sum(m => m.AmountCents);
            var why = there == each.Cents ? "" : there - back == each.Cents ? $", {MoneyText.Format(there)} there and {MoneyText.Format(back)} back" : $", {MoneyText.Format(there)} less what came back";
            return $"{(planned is null ? "" : "Planned ")}{MoneyText.Format(each.Cents)}{why}, {FlowText.Count(flow, count)}, {FlowText.Days(first, until)}{(planned is null ? "" : $". {PlannedView.Words(DuesOf(each))}")}";
        }
    }

    /// <summary>Where the planned payments are told one by one.</summary>
    private const string PlannedList = "#planned";

    /// <summary>The id of an account's own figures on the page.</summary>
    public static string CardId(string accountId) => "flow-" + accountId;

    /// <summary>To an account's figures from the same page. They are inside its line, which a browser opens to show what a link leads to.</summary>
    public static string CardLink(string accountId) => $"#{CardId(accountId)}-sums";

    private static bool IsOutside(End end) => end.Kind is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.NotSorted or FlowEndKind.NotMatched;

    private static string Name(End end, bool from) => FlowText.End(new() { Kind = end.Kind, Name = end.Name }, from);

    /// <summary>What there is to draw, one way only, with the least of what there is too much of made one.</summary>
    private static Dictionary<(End From, End To), Flow> Gather(GetFlowResponse flow, List<string> notes)
    {
        var moved = flow.Movements.Where(m => m.OneWayCents > 0).Select(m => (From: EndOf(m.From), To: EndOf(m.To), Movement: m)).ToList();
        var passed = moved.Where(m => m.From.Kind == FlowEndKind.Account).Select(m => m.From).ToHashSet();
        var renamed = new Dictionary<(End End, FlowSide Side), End>();

        Fold(FlowSide.Ending, e => e.Kind == FlowEndKind.Spending, MostSpending, n => new(FlowEndKind.Spending, Name: $"Other spending, {n} groups"));
        Fold(FlowSide.Source, e => e.Kind is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.OtherAccount, MostSources, n => new(FlowEndKind.Income, Name: $"{n} other sources"));
        Fold(FlowSide.Ending, e => e.Kind is FlowEndKind.Account or FlowEndKind.ValuedAccount, MostKept, n => new(FlowEndKind.ValuedAccount, Guid.Empty, $"{n} other accounts"));
        var others = Fold(FlowSide.Box, e => e.Kind == FlowEndKind.Account, MostBoxes, n => new(FlowEndKind.Account, Guid.Empty, $"{n} other accounts"));
        if (others > 0)
        {
            notes.Add($"The {others} accounts with the least moving through them are drawn as one, without what moved among them. Each has its own figures below.");
        }

        var gathered = moved.Select(m => (From: Now(m.From, isFrom: true), To: Now(m.To, isFrom: false), m.Movement)).Where(m => m.From != m.To).GroupBy(m => (m.From, m.To))
            .ToDictionary(g => g.Key, g => new Flow(g.Sum(m => m.Movement.OneWayCents), [.. g.Select(m => m.Movement)]));
        // Making one of several accounts can close a loop that none of them was in.
        var left = gathered.ToDictionary(g => g.Key, g => g.Value.Cents);
        if (others > 0) MoneyFlow.TakeOffLoops(left);
        return left.Where(l => l.Value > 0).ToDictionary(l => l.Key, l => gathered[l.Key] with { Cents = l.Value });

        FlowSide SideOf(End end, bool isFrom) => passed.Contains(end) ? FlowSide.Box : isFrom ? FlowSide.Source : FlowSide.Ending;
        End Now(End end, bool isFrom) => renamed.GetValueOrDefault((end, SideOf(end, isFrom)), end);
        static End EndOf(FlowEnd end) => new(end.Kind, Guid.TryParse(end.AccountId, out var id) ? id : null, end.Name);

        int Fold(FlowSide side, Func<End, bool> which, int most, Func<int, End> into)
        {
            var sizes = moved.SelectMany(m => new[] { (End: m.From, Side: SideOf(m.From, true), m.Movement.OneWayCents), (End: m.To, Side: SideOf(m.To, false), m.Movement.OneWayCents) })
                .Where(x => x.Side == side && which(x.End)).GroupBy(x => x.End).OrderByDescending(g => g.Sum(x => x.OneWayCents)).ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Key).ToList();
            if (sizes.Count <= most) return 0;
            var rest = sizes.Skip(most - 1).ToList();
            foreach (var end in rest) renamed[(end, side)] = into(rest.Count);
            return rest.Count;
        }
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

            var crossed = Crossed();
            if (crossed >= fewest) continue;
            (best, fewest) = ([.. columns.Select(c => c.ToList())], crossed);
        }

        for (var i = 0; i < columns.Count; i++) columns[i] = best[i];

        static double Size(Node node) => Math.Max(node.In.Sum(p => p.Thickness), node.Out.Sum(p => p.Thickness));

        // A thick band crossed is worse than a thin one.
        double Crossed()
        {
            var total = 0.0;
            for (var i = 1; i < columns.Count; i++)
            {
                var (left, right) = (columns[i - 1], columns[i]);
                var pieces = right.SelectMany((n, to) => n.In.Select(p => (From: left.IndexOf(p.From), To: to, p.Thickness))).ToList();
                for (var a = 0; a < pieces.Count; a++)
                    for (var b = a + 1; b < pieces.Count; b++)
                        if ((pieces[a].From - pieces[b].From) * (pieces[a].To - pieces[b].To) < 0) total += 1 + Math.Min(pieces[a].Thickness, pieces[b].Thickness);
            }

            return total;
        }
    }

    /// <summary>Moves each node towards what it is joined to, keeping its column's order and the space between. Gives the picture's height.</summary>
    private static double Place(List<List<Node>> columns)
    {
        var height = columns.Max(c => c.Sum(n => n.Height) + ((c.Count - 1) * Between));
        foreach (var column in columns)
        {
            var y = (height - column.Sum(n => n.Height) - ((column.Count - 1) * Between)) / 2;
            foreach (var node in column)
            {
                node.Y = y;
                y += node.Height + Between;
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
                    top = node.Y + node.Height + Between;
                }

                var bottom = height;
                foreach (var node in column.AsEnumerable().Reverse())
                {
                    node.Y = Math.Min(node.Y, bottom - node.Height);
                    bottom = node.Y - Between;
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
    }

    /// <summary>Two lines at most, cut with an ellipsis: the whole of it is in the tooltip and in the figures below.</summary>
    internal static IReadOnlyList<string> Wrap(string text, int across)
    {
        if (text.Length <= across) return [text];
        var space = text.LastIndexOf(' ', across);
        var (first, rest) = space > 0 ? (text[..space], text[(space + 1)..]) : (text[..across], text[across..]);
        return [first, rest.Length <= across ? rest : rest[..(across - 1)].TrimEnd() + "…"];
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
