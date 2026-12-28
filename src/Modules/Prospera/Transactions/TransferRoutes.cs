namespace Prospera.Server.Transactions;

/// <summary>A transaction that may be one side of a transfer.</summary>
/// <param name="Words">What its description says: <see cref="TransferWords"/>.</param>
/// <param name="Refused">Only a person links it: it was undone, is sorted, or may be a refund. It still stands in the way of what it could be the other side of.</param>
/// <param name="WaitsFor">The account it is marked as a transfer to or from, when it waits for its other side.</param>
internal sealed record TransferSide(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string Words, bool Refused = false, Guid? WaitsFor = null);

/// <summary>Two sides of one transfer, and what makes it certain, in words to show.</summary>
internal sealed record LearntPair(Guid OutId, Guid InId, string Reason);

/// <summary>A side whose other side isn't here, and the account it always goes to or comes from.</summary>
internal sealed record LearntSide(Guid Id, Guid OtherAccountId, string Reason);

/// <summary>
/// Where money with certain words on it has gone, learnt only from what people confirmed. Prospera's own links teach nothing, so a mistake
/// can't confirm itself. What speaks against words is each link with them that a person undid, and each transaction with them that is sorted as something else or
/// pays a bill. With as much against them as for them they are in doubt, and nothing with them is linked.
/// </summary>
internal sealed class TransferRoutes
{
    /// <summary>How often words must have gone to one account, and never another, before one side is enough.</summary>
    public const int OneSideTimes = 3;

    private readonly record struct Key(Guid AccountId, bool MoneyIn, string Words);

    private sealed class Seen
    {
        public Dictionary<Guid, (int Times, DateOnly Last)> Accounts { get; } = [];
        public int Against { get; set; }
        public int Times => Accounts.Values.Sum(a => a.Times);
        public bool InDoubt => Against > 0 && Against >= Times;
    }

    private readonly Dictionary<Key, Seen> seen = [];
    private readonly HashSet<(Guid AccountId, bool MoneyIn, Guid Other)> ways = [], linkedWays = [];
    private readonly HashSet<(Key Key, Guid Other)> came = [];
    private readonly Dictionary<(Guid AccountId, bool MoneyIn, Guid Other), HashSet<string>> mayBe = [];
    /// <summary>Where each way of saying it went, from whichever account. One that names a place goes to the same one from everywhere.</summary>
    private readonly Dictionary<(bool MoneyIn, string Words), HashSet<Guid>> places = [];

    /// <summary>Whether nothing was ever confirmed, so there is nothing to go by.</summary>
    public bool IsEmpty => !seen.Values.Any(s => s.Accounts.Count > 0);

    public void Confirmed(Guid accountId, bool moneyIn, string words, Guid other, int times, DateOnly last)
    {
        if (words.Length == 0) return; // Only a number, or nothing: it could be anything.
        var accounts = Of(accountId, moneyIn, words).Accounts;
        var before = accounts.GetValueOrDefault(other);
        accounts[other] = (before.Times + times, last > before.Last ? last : before.Last);
        ways.Add((accountId, moneyIn, other));
        if (!places.TryGetValue((moneyIn, words), out var to)) places[(moneyIn, words)] = to = [];
        to.Add(other);
    }

    /// <summary>
    /// A side that Prospera linked. It is no reason to link another, but the next one from there should say the same: until a person says how that account writes it,
    /// other words are strange.
    /// </summary>
    public void Linked(Guid accountId, bool moneyIn, string words, Guid other)
    {
        linkedWays.Add((accountId, moneyIn, other));
        came.Add((new(accountId, moneyIn, words), other));
    }

    /// <summary>A pair that nobody linked, and that Prospera may usually have.</summary>
    public void MayHaveLinked(Guid accountId, bool moneyIn, string words, Guid other)
    {
        if (!mayBe.TryGetValue((accountId, moneyIn, other), out var said)) mayBe[(accountId, moneyIn, other)] = said = [];
        said.Add(words);
    }

    /// <summary>
    /// What a person says now of one transaction, about all with its words: they go there. It takes the place of everything known of those words,
    /// and once is enough.
    /// </summary>
    public void Said(TransferSide side, Guid other)
    {
        if (side.Words.Length == 0) return;
        var known = new Seen();
        known.Accounts[other] = (OneSideTimes, side.Date);
        seen[new(side.AccountId, side.AmountCents > 0, side.Words)] = known;
        ways.Add((side.AccountId, side.AmountCents > 0, other));
        places[(side.AmountCents > 0, side.Words)] = [other];
    }

    /// <summary>Transactions with these words that weren't a transfer: a person undid the link, or they are sorted as something else.</summary>
    public void Against(Guid accountId, bool moneyIn, string words, int times)
    {
        if (words.Length > 0) Of(accountId, moneyIn, words).Against += times;
    }

    private Seen Of(Guid accountId, bool moneyIn, string words)
    {
        var key = new Key(accountId, moneyIn, words);
        return seen.TryGetValue(key, out var found) ? found : seen[key] = new();
    }

    private Seen? Find(TransferSide side) => seen.GetValueOrDefault(new(side.AccountId, side.AmountCents > 0, side.Words));

    /// <summary>Whether as much speaks against these words as for them.</summary>
    public bool InDoubt(TransferSide side) => Find(side) is { InDoubt: true };

    /// <summary>Whether such words went to that account before, and to no other. A bank that writes only "Internet transfer" says nothing with it once they went to two.</summary>
    public bool Goes(TransferSide side, Guid other) => Find(side) is { InDoubt: false, Accounts.Count: 1 } known && known.Accounts.ContainsKey(other);

    /// <summary>
    /// Whether two sides are certainly one transfer, if nothing else could be: both sides' words went to the other's account, or one's did and nothing is known of
    /// how the other account writes it. One of them has to name the place, so its words went to that same account from wherever they were on;
    /// and two that say the same with a new reference on each name none.
    /// </summary>
    public bool Certain(TransferSide paid, TransferSide got)
    {
        if (paid.Words == got.Words && paid.Words.Contains(TransferWords.Reference)) return false;
        var (goes, comes) = (Goes(paid, got.AccountId), Goes(got, paid.AccountId));
        return ((goes && Names(paid)) || (comes && Names(got))) && (goes || IsNoStranger(paid, got.AccountId)) && (comes || IsNoStranger(got, paid.AccountId));
    }

    private bool Names(TransferSide side) => places.GetValueOrDefault((side.AmountCents > 0, side.Words)) is { Count: 1 };

    /// <summary>Whether nothing says how an account writes what goes to that other, or this is how: its words went there, if elsewhere too, or Prospera linked one that said the same.</summary>
    private bool IsNoStranger(TransferSide side, Guid other)
    {
        if (Find(side) is { InDoubt: false } known && known.Accounts.ContainsKey(other)) return true;
        var way = (side.AccountId, side.AmountCents > 0, other);
        if (mayBe.GetValueOrDefault(way) is { } said && said.Any(words => words != side.Words)) return false;
        return !ways.Contains(way) && (!linkedWays.Contains(way) || came.Contains((new(side.AccountId, side.AmountCents > 0, side.Words), other)));
    }

    /// <summary>Whether such words are known, and never went to that account.</summary>
    public bool Never(TransferSide side, Guid other) => Find(side) is { Accounts.Count: > 0 } known && !known.Accounts.ContainsKey(other);

    /// <summary>The account that such words always went to, often enough that the other side needn't be here, and with nothing against it; null when there is none.</summary>
    public (Guid AccountId, DateOnly Last)? Always(TransferSide side) =>
        Find(side) is { Against: 0, Accounts.Count: 1 } known && Names(side) && known.Accounts.Single() is var (account, (times, last)) && times >= OneSideTimes ? (account, last) : null;

    /// <summary>For each account, those that some words on it always go to.</summary>
    public ILookup<Guid, Guid> AlwaysTo => seen.Where(s => s.Value is { Against: 0, Accounts.Count: 1 } && s.Value.Times >= OneSideTimes)
        .Select(s => (From: s.Key.AccountId, To: s.Value.Accounts.Keys.Single())).Distinct().ToLookup(s => s.From, s => s.To);

    /// <summary>"goes there every time, last on 3 Feb".</summary>
    public string Why(TransferSide side, Guid other)
    {
        var way = side.AmountCents < 0 ? "goes there every time" : "comes from there every time";
        return $"{way}, last on {PaymentLinker.Day(Find(side)!.Accounts[other].Last)}";
    }
}

/// <summary>Finds the pairs that <see cref="TransferRoutes"/> leaves only one answer for, however many have the same amount.</summary>
internal static class RouteMatcher
{
    private sealed class Row(TransferSide side)
    {
        public TransferSide Side { get; } = side;
        public List<Edge> Edges { get; } = [];
        public bool IsTaken { get; set; }
        public bool IsWaiting => Side.WaitsFor is not null;
        /// <summary>Whether it can only be linked by a person.</summary>
        public bool IsBarred { get; set; }
    }

    /// <summary>Two that could be one transfer, and whether each side's words went to the other's account before.</summary>
    /// <param name="IsKnown">Whether that is enough to link them.</param>
    private sealed record Edge(Row Out, Row In, bool OutGoes, bool InGoes, bool IsKnown)
    {
        public int Days { get; } = Math.Abs(Out.Side.Date.DayNumber - In.Side.Date.DayNumber);
        public bool IsOpen => !Out.IsTaken && !In.IsTaken;
        public Row Other(Row row) => row == Out ? In : Out;
        /// <summary>Whether a side's own words went to the other's account.</summary>
        public bool Goes(Row row) => row == Out ? OutGoes : InGoes;
    }

    /// <summary>
    /// Pairs opposite amounts in different accounts, at most so many days apart. One whose words are known and never went to the other's account
    /// isn't a pair, or with a side that waits is one only a person makes. Of what is left, two are linked when <see cref="TransferRoutes.Certain"/> says so. Everything else either could belong to must be as good: in that same account, and with the same words, or words known to go there where
    /// this one's are too. Which of those it is then changes nothing that counts.
    /// The nearest dates come first, and each pair that is made may settle another.
    /// </summary>
    /// <returns>The pairs, and every side that could still belong to one that wasn't made.</returns>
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

    /// <summary>Whether everything else that a side could belong to is as good as this.</summary>
    private static bool IsOnly(Edge edge, Row row)
    {
        var other = edge.Other(row);
        return row.Edges.All(e => e == edge || !e.IsOpen || (e.Other(row) is var rival && !rival.IsBarred && rival.IsWaiting == other.IsWaiting && rival.Side.AccountId == other.Side.AccountId
            && (rival.Side.Words == other.Side.Words || (e.Goes(rival) && edge.Goes(other)))));
    }

    /// <summary>
    /// What always goes to one account, whose own records don't reach the days its other side would have. Where they do and nothing fits, the money may
    /// have gone somewhere else this time.
    /// </summary>
    /// <param name="open">Those that could still belong to a pair: a person says which.</param>
    /// <param name="recorded">The first and last date of each account's transactions; null for one that has none.</param>
    public static IReadOnlyList<LearntSide> OneSided(
        IEnumerable<TransferSide> sides, TransferRoutes routes, IReadOnlySet<Guid> open, IReadOnlyDictionary<Guid, (DateOnly First, DateOnly Last)?> recorded, int daysApart) =>
    [
        .. from side in sides
           where !side.Refused && side.WaitsFor is null && side.AmountCents != 0 && !open.Contains(side.Id)
           let always = routes.Always(side)
           where always is not null && recorded.TryGetValue(always.Value.AccountId, out var records) && !Covers(records, side.Date, daysApart)
           select new LearntSide(side.Id, always.Value.AccountId, routes.Why(side, always.Value.AccountId)),
    ];

    /// <summary>Whether an account's records go on past the few days a transfer takes, so that the other side would be there.</summary>
    public static bool Covers((DateOnly First, DateOnly Last)? recorded, DateOnly date, int daysApart) =>
        recorded is { } r && r.First <= date && r.Last.DayNumber > date.DayNumber + daysApart;
}
