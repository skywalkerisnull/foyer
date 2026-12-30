using Prospera.Server.Transactions;

namespace Prospera.UnitTests.OldWays;

/// <summary>How sides were paired while it compared everything with everything. It is here only to hold the way that replaced it against: both must say the same.</summary>
internal static class OldRouteMatcher
{
    private sealed class Row(TransferSide side)
    {
        public TransferSide Side { get; } = side;
        public List<Edge> Edges { get; } = [];
        public bool IsTaken { get; set; }
        public bool IsWaiting => Side.WaitsFor is not null;
        public bool IsBarred { get; set; }
    }
    private sealed record Edge(Row Out, Row In, bool OutGoes, bool InGoes, bool IsKnown)
    {
        public int Days { get; } = Math.Abs(Out.Side.Date.DayNumber - In.Side.Date.DayNumber);
        public bool IsOpen => !Out.IsTaken && !In.IsTaken;
        public Row Other(Row row) => row == Out ? In : Out;
        public bool Goes(Row row) => row == Out ? OutGoes : InGoes;
    }
    public static (IReadOnlyList<LearntPair> Pairs, IReadOnlySet<Guid> Open) Pair(IEnumerable<TransferSide> sides, TransferRoutes routes, int daysApart)
    {
        var pairs = new List<LearntPair>();
        var open = new HashSet<Guid>();
        foreach (var same in sides.Where(s => s.AmountCents != 0).GroupBy(s => Math.Abs(s.AmountCents)))
        {
            var rows = same.Select(s => new Row(s) { IsBarred = s.Refused || routes.InDoubt(s) }).OrderBy(r => r.Side.Date).ThenBy(r => r.Side.Id).ToList();
            var edges = Edges(rows, routes, daysApart);
            // First all of them, then those whose rivals a pair took away.
            var next = edges.Where(e => e.IsKnown).ToList();
            while (next.Count > 0)
            {
                var beside = new HashSet<Edge>();
                foreach (var edge in next.OrderBy(e => e.Days).ThenBy(e => e.Out.Side.Date).ThenBy(e => e.Out.Side.Id).ThenBy(e => e.In.Side.Id))
                {
                    if (!edge.IsOpen || edge.Out.IsBarred || edge.In.IsBarred || !IsOnly(edge, edge.Out) || !IsOnly(edge, edge.In)) continue;
                    edge.Out.IsTaken = edge.In.IsTaken = true;
                    var (outgoing, incoming) = (edge.Out.Side, edge.In.Side);
                    pairs.Add(new(outgoing.Id, incoming.Id, edge.OutGoes ? routes.Why(outgoing, incoming.AccountId) : routes.Why(incoming, outgoing.AccountId)));
                    foreach (var neighbour in new[] { edge.Out, edge.In }.SelectMany(r => r.Edges.Where(e => !e.Other(r).IsTaken).Select(e => e.Other(r))))
                    {
                        beside.UnionWith(neighbour.Edges.Where(e => e.IsOpen && e.IsKnown));
                    }
                }

                next = [.. beside];
            }

            foreach (var edge in edges.Where(e => e.IsOpen)) open.UnionWith([edge.Out.Side.Id, edge.In.Side.Id]);
        }

        return (pairs, open);
    }

    private static List<Edge> Edges(List<Row> rows, TransferRoutes routes, int daysApart)
    {
        var edges = new List<Edge>();
        var received = rows.Where(r => r.Side.AmountCents > 0).ToList();
        var first = 0;
        foreach (var outgoing in rows.Where(r => r.Side.AmountCents < 0))
        {
            while (first < received.Count && received[first].Side.Date.DayNumber < outgoing.Side.Date.DayNumber - daysApart) first++;
            for (var i = first; i < received.Count && received[i].Side.Date.DayNumber <= outgoing.Side.Date.DayNumber + daysApart; i++)
            {
                var (paid, got) = (outgoing.Side, received[i].Side);
                if (paid.AccountId == got.AccountId || (paid.WaitsFor ?? got.AccountId) != got.AccountId || (got.WaitsFor ?? paid.AccountId) != paid.AccountId) continue;
                if (outgoing.IsWaiting && received[i].IsWaiting) continue; // Two marks that may be one payment are a person's to join.
                var elsewhere = routes.Never(paid, got.AccountId) || routes.Never(got, paid.AccountId);
                // Whatever its words say, it may be what a waiting side waits for: it stands in the way of others, and only a person links it.
                if (elsewhere && !outgoing.IsWaiting && !received[i].IsWaiting) continue;
                var (goes, comes) = (routes.Goes(paid, got.AccountId), routes.Goes(got, paid.AccountId));
                var edge = new Edge(outgoing, received[i], goes, comes, !elsewhere && routes.Certain(paid, got));
                edges.Add(edge);
                outgoing.Edges.Add(edge);
                received[i].Edges.Add(edge);
            }
        }

        return edges;
    }
    private static bool IsOnly(Edge edge, Row row)
    {
        var other = edge.Other(row);
        return row.Edges.All(e => e == edge || !e.IsOpen || (e.Other(row) is var rival && !rival.IsBarred && rival.IsWaiting == other.IsWaiting && rival.Side.AccountId == other.Side.AccountId
            && (rival.Side.Words == other.Side.Words || (e.Goes(rival) && edge.Goes(other)))));
    }
}
