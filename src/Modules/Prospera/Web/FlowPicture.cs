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
    public string Title => $"{Name}: {Told}";
}

/// <summary>
/// The flow picture (a Sankey): where every node and band goes. Money runs left to right, from income through the accounts, in the
/// order it reached them, to where it ended. Each band is as thick as its money, and no thinner than can be seen. What each box
/// took in and what left it are equal, with the change in its balance drawn beside it. The narrow one, for a phone, is the same
/// turned to run from top to bottom: a row takes as many as it has room for, and what ends does so right under where it left.
/// </summary>
public sealed record FlowPicture(double Width, double Height, IReadOnlyList<FlowNode> Nodes, IReadOnlyList<FlowBand> Bands, IReadOnlyList<string> Notes)
{
    /// <summary>More accounts than this are drawn as one, the smallest first.</summary>
    public const int MostBoxes = 12;
    /// <summary>More places than these for money to end are drawn as one.</summary>
    public const int MostSpending = 7, MostKept = 9, MostSources = 7;

    /// <summary>How wide the narrow one is drawn, which is about what a phone shows it at.</summary>
    public const double NarrowWidth = 340;

    private const double NameWidth = 124, BarWidth = 8, BoxWidth = 126, EndWidth = 156, GapLeast = 82, GapPlanned = 118, GapMost = 190, Wide = 950;
    private const double Tall = 330, LineHeight = 15, SlotLeast = 17, Between = 14, Thinnest = 2, Filled = 8, StubLength = 16;
    // The narrow one: its money's whole width, the space between two boxes and between two bands that pass a row, and a letter's width.
    private const double NarrowThick = 120, BoxesApart = 10, BandsApart = 4, NarrowStub = 12, Letter = 7.4, Finger = 44;

    /// <summary>How many of each are drawn before the smallest are made one.</summary>
    private sealed record Limits(int Boxes, int Spending, int Kept, int Sources);

    private static readonly Limits Roomy = new(MostBoxes, MostSpending, MostKept, MostSources);
    /// <summary>For the narrow one: the first of these that fits.</summary>
    private static readonly Limits[] Tighter = [new(10, 5, 5, 4), new(6, 3, 3, 3), new(4, 2, 2, 2), new(2, 1, 1, 1)];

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
    public static FlowPicture? Of(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned = null) => Of(flow, planned, Roomy, narrow: false);

    /// <summary>The same for a phone, from top to bottom.</summary>
    public static FlowPicture? Narrow(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned = null)
    {
        FlowPicture? picture = null;
        foreach (var limits in Tighter)
        {
            picture = Of(flow, planned, limits, narrow: true);
            if (picture is null || picture.Width <= NarrowWidth) break;
        }

        return picture;
    }

    // Written for the wide one: a column is a row of the narrow one, and up and down are across it.
    private static FlowPicture? Of(GetFlowResponse flow, IReadOnlyList<PlannedMovement>? planned, Limits limits, bool narrow)
    {
        var notes = new List<string>();
        var flows = Gather(flow, limits, notes);
        if (flows.Count == 0) return null;

        var paysOn = flows.Keys.Where(k => k.From.Kind == FlowEndKind.Account).Select(k => k.From).ToHashSet();
        var nodes = new Dictionary<(End End, FlowSide Side), Node>();
        var steps = new Dictionary<End, int>();
        var last = paysOn.Select(StepOf).DefaultIfEmpty(0).Max() + 1;
        var ways = new List<(End From, End To, Flow Flow, List<Piece> Pieces)>();
        var most = Math.Max(flows.Where(f => !paysOn.Contains(f.Key.From)).Sum(f => f.Value.Cents), paysOn.GroupBy(StepOf).Select(g => g.Sum(e => Math.Max(In(e), Out(e)))).DefaultIfEmpty(1).Max());
        // However its rows fall, no more passes between two of them than came in or was drawn from a balance.
        if (narrow) most = flows.Where(f => !paysOn.Contains(f.Key.From)).Sum(f => f.Value.Cents) + paysOn.Sum(e => Math.Max(0, -Change(e)));
        double Scale(long cents) => Math.Max(Thinnest, cents * (narrow ? NarrowThick : Tall) / most);
        if (narrow) last = Rows();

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
        foreach (var node in nodes.Values.Where(_ => !narrow))
        {
            var words = node.Side == FlowSide.Box ? 3 : 1;
            node.Height = Math.Max(((Words(node).Count + words) * LineHeight) + (node.Side == FlowSide.Box ? 12 : 2),
                Math.Max(OutSlots(node), node.In.Sum(p => p.Thickness + 1) + DrawnOn(node)));
        }

        Order(columns);
        var height = narrow ? Place(columns, Apart, NarrowWidth) : Place(columns, (_, _) => Between);
        foreach (var node in columns.SelectMany(c => c)) Ports(node);

        var boxes = last - 1;
        var gap = Math.Clamp((Wide - NameWidth - (2 * BarWidth) - EndWidth - (boxes * BoxWidth)) / (boxes + 1), planned is null ? GapLeast : GapPlanned, GapMost);
        // Rows are further apart where a band goes further across, so that none lies flat. Over the first is room for what is drawn from a balance.
        var tops = new List<double> { nodes.Values.Any(n => n.Column == 0 && DrawnOn(n) > 0) ? NarrowStub : 0 };
        if (narrow) foreach (var column in columns) tops.Add(tops[^1] + DeepOf(column) + Math.Clamp(28 + (0.2 * column.SelectMany(n => n.Out).Select(p => Math.Abs(p.FromY - p.ToY)).DefaultIfEmpty(0).Max()), 36, 72));
        double LeftOf(int column) => narrow ? tops[column] : column == 0 ? NameWidth : NameWidth + BarWidth + gap + ((column - 1) * (BoxWidth + gap));
        double WidthOf(int column) => narrow ? DeepOf(columns[column]) : column == 0 || column == last ? BarWidth : BoxWidth;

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
            bands.Add(new(kind, path, filled, thickness, LeftOf(pieces[0].From.Column) + WidthOf(pieces[0].From.Column) + 4, pieces[0].FromY, labelled && !narrow ? MoneyText.Format(each.Cents) + unseen : "",
                $"{Name(from, true)} to {Name(to, false)}", Told(from, to, each), Link(from, to, each), look));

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
            var (x, y) = change > 0 ? (LeftOf(box.Column) + WidthOf(box.Column), box.Y + box.Height - Pad(box, OutSlots(box)) - (Slot(thickness) / 2)) : (LeftOf(box.Column) - stub, box.Y + Pad(box, box.In.Sum(p => p.Thickness + 1) + DrawnOn(box)) + (thickness / 2));
            bands.Add(new(BandKind.Balance, $"M{At(x, y)}{(narrow ? "v" : "h")}{stub}", false, thickness, x, y, "", (change > 0, planned is null) switch
            {
                (true, true) => $"Left in {box.End.Name}",
                (false, true) => $"From {box.End.Name}'s balance",
                (true, false) => $"Planned to stay in {box.End.Name}",
                _ => $"Planned to come from {box.End.Name}'s balance",
            }, MoneyText.Format(Math.Abs(change)) + (planned is not null ? "" : change > 0 ? ", added to its balance" : ", more went out than came in"), null));
        }

        if (narrow) return new(height, LeftOf(last) + WidthOf(last) + (nodes.Values.Any(n => n.Column == last && n.Side == FlowSide.Box && Change(n.End) > 0) ? NarrowStub : 0), [.. nodes.Values.Select(Draw)], bands, notes);
        return new(LeftOf(last) + BarWidth + EndWidth, height, [.. nodes.Values.Select(Draw)], bands, notes);

        long In(End end) => flows.Where(f => f.Key.To == end).Sum(f => f.Value.Cents);
        long Out(End end) => flows.Where(f => f.Key.From == end).Sum(f => f.Value.Cents);
        long Change(End box) => In(box) - Out(box);
        double DrawnOn(Node node) => node.Side == FlowSide.Box && Change(node.End) < 0 ? Scale(-Change(node.End)) + 1 : 0;
        // Beside each that leaves is its amount, unless it is narrow.
        double Slot(double thickness) => narrow ? thickness + 1 : Math.Max(SlotLeast, thickness);
        double OutSlots(Node node) => node.Out.Sum(p => Slot(p.Thickness)) + (node.Side == FlowSide.Box && Change(node.End) > 0 ? Slot(Scale(Change(node.End))) : 0);
        string At(double along, double across) => narrow ? Invariant($"{across:0.#} {along:0.#}") : Invariant($"{along:0.#} {across:0.#}");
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
                var slot = node.IsBend ? node.Height : Slot(piece.Thickness);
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

        // How far down a row of the narrow one goes: a name, an amount, and room for a finger.
        double DeepOf(List<Node> row) => Math.Max(Finger, row.Where(n => !n.IsBend).Select(n => ((Words(n).Count + 1) * LineHeight) + 12).DefaultIfEmpty(0).Max());
        IReadOnlyList<string> Words(Node node) => narrow ? Wrap(NameOf(node), 14, most: 3) : Wrap(NameOf(node), node.Side == FlowSide.Ending ? 22 : 17);

        // Gives each node of the narrow one its row, from the top: under all that pays into it, and as soon as there is room beside what only passes. Says which is the last.
        int Rows()
        {
            foreach (var (from, to) in flows.OrderByDescending(f => f.Value.Cents).ThenBy(f => f.Key.From.Name, StringComparer.Ordinal).ThenBy(f => f.Key.To.Name, StringComparer.Ordinal).Select(f => f.Key)) (NodeOf(from, isFrom: true).Column, NodeOf(to, isFrom: false).Column) = (-1, -1);
            var ways = flows.Select(f => (From: NodeOf(f.Key.From, isFrom: true), To: NodeOf(f.Key.To, isFrom: false), Thickness: Scale(f.Value.Cents))).ToList();
            foreach (var node in nodes.Values)
            {
                var (into, outOf) = (ways.Where(w => w.To == node).Sum(w => w.Thickness + 1), ways.Where(w => w.From == node).Sum(w => w.Thickness + 1));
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
            var (into, outOf) = (In(node.End), Out(node.End));
            return node.Side != FlowSide.Box ? [MoneyText.Format(node.Side == FlowSide.Source ? outOf : into)] : [into > 0 ? $"In {MoneyText.Format(into)}" : $"Out {MoneyText.Format(outOf)}"];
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
            var kind = node.Side switch { FlowSide.Source => BandKind.In, FlowSide.Ending when node.End.Kind == FlowEndKind.Account && account?.Kind.IsDebt() == false => BandKind.Balance, _ => IsOutside(node.End) ? BandKind.Out : BandKind.Between };
            var href = account is null ? null : planned is null ? CardLink(account.AccountId) : PlannedList;
            return narrow
                ? new(node.Side, kind, node.Y, LeftOf(node.Column), node.Height, WidthOf(node.Column), Words(node), Drawn(node), name, amounts, href)
                : new(node.Side, kind, LeftOf(node.Column), node.Y, WidthOf(node.Column), node.Height, Words(node), amounts, name, amounts, href);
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
    private static Dictionary<(End From, End To), Flow> Gather(GetFlowResponse flow, Limits limits, List<string> notes)
    {
        var moved = flow.Movements.Where(m => m.OneWayCents > 0).Select(m => (From: EndOf(m.From), To: EndOf(m.To), Movement: m)).ToList();
        var passed = moved.Where(m => m.From.Kind == FlowEndKind.Account).Select(m => m.From).ToHashSet();
        var renamed = new Dictionary<(End End, FlowSide Side), End>();

        Fold(FlowSide.Ending, e => e.Kind == FlowEndKind.Spending, limits.Spending, n => new(FlowEndKind.Spending, Name: limits == Roomy ? $"Other spending, {n} groups" : $"{n} other kinds of spending"));
        Fold(FlowSide.Source, e => e.Kind is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.OtherAccount, limits.Sources, n => new(FlowEndKind.Income, Name: $"{n} other sources"));
        Fold(FlowSide.Ending, e => e.Kind is FlowEndKind.Account or FlowEndKind.ValuedAccount, limits.Kept, n => new(FlowEndKind.ValuedAccount, Guid.Empty, $"{n} other accounts"));
        var others = Fold(FlowSide.Box, e => e.Kind == FlowEndKind.Account, limits.Boxes, n => new(FlowEndKind.Account, Guid.Empty, $"{n} other accounts"));
        if (others > 0)
        {
            notes.Add($"The {others} accounts with the least moving through them are drawn as one, without what moved among them, or what went there and came back. Each has its own figures below.");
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
