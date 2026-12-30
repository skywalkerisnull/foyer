using Prospera.Server.Infrastructure;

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
    /// <summary>Where each way of saying it went, from whichever account. One that names a place goes to the same one from everywhere.</summary>
    private readonly Dictionary<(bool MoneyIn, string Words), HashSet<Guid>> places = [];

    /// <summary>Whether nothing was ever confirmed, so there is nothing to go by.</summary>
    public bool IsEmpty => !seen.Values.Any(s => s.Accounts.Count > 0);

    /// <summary>All words that anything is known of, on whichever account. Any others are alike to every question here.</summary>
    public HashSet<string> KnownWords() => [.. seen.Keys.Select(k => k.Words), .. came.Select(c => c.Key.Words), .. places.Keys.Select(p => p.Words)];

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
    /// <summary>
    /// Sides that could belong to the same others: on one account and day, the same way, and with the same words. Those whose words no route knows are together whatever they say, since what they
    /// say only matters where two of them are held against each other.
    /// </summary>
    private sealed class Alike
    {
        private readonly TransferSide[] sides;
        private readonly Untaken open;
        /// <summary>How many of those left have each words.</summary>
        private readonly Dictionary<string, int> said;

        public Alike(IEnumerable<TransferSide> those, bool isBarred)
        {
            sides = [.. those.OrderBy(s => s.Id)];
            open = new(sides.Length);
            said = sides.CountBy(s => s.Words).ToDictionary();
            (Left, IsBarred) = (sides.Length, isBarred);
        }

        /// <summary>One of them, for what they have in common.</summary>
        public TransferSide Like => sides[0];
        public int Left { get; private set; }
        public bool IsWaiting => Like.WaitsFor is not null;
        /// <summary>Whether they can only be linked by a person.</summary>
        public bool IsBarred { get; }
        public List<Way> Ways { get; } = [];

        public bool SaysTheSame(Alike other) => said.Count == 1 && other.said.Count == 1 && said.Keys.First() == other.said.Keys.First();

        /// <summary>The place of the first that is left; the number of them when none is.</summary>
        /// <param name="after">Only those that come after this one.</param>
        public int First(Guid? after = null)
        {
            var (low, high) = (0, after is null ? 0 : sides.Length);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (sides[middle].Id.CompareTo(after!.Value) <= 0) low = middle + 1;
                else high = middle;
            }

            return open.From(low);
        }

        public TransferSide? At(int place) => place < sides.Length ? sides[place] : null;

        /// <returns>Whether that can settle something: none is left, or those that are now say the same.</returns>
        public bool Take(int place)
        {
            open.Take(place);
            Left--;
            var words = sides[place].Words;
            if (--said[words] > 0) return false;
            said.Remove(words);
            return said.Count <= 1;
        }

        public IEnumerable<Guid> OpenIds()
        {
            for (var i = open.From(0); i < sides.Length; i = open.From(i + 1)) yield return sides[i].Id;
        }
    }

    /// <summary>Two lots of sides that could be transfers, and whether each one's words went to the other's account before.</summary>
    /// <param name="IsKnown">Whether that is enough to link them.</param>
    private sealed record Way(Alike Out, Alike In, bool OutGoes, bool InGoes, bool IsKnown)
    {
        public int Days { get; } = Math.Abs(Out.Like.Date.DayNumber - In.Like.Date.DayNumber);
        public bool IsOpen => Out.Left > 0 && In.Left > 0;
        public Alike Other(Alike one) => one == Out ? In : Out;
        /// <summary>Whether one's own words went to the other's account.</summary>
        public bool Goes(Alike one) => one == Out ? OutGoes : InGoes;
        /// <summary>Whether nothing else is in the way, and when that was last looked at.</summary>
        public (int At, bool Is) Sure { get; set; } = (-1, false);
    }

    /// <summary>
    /// Pairs opposite amounts in different accounts, at most so many days apart. One whose words are known and never went to the other's account
    /// isn't a pair, or with a side that waits is one only a person makes. Of what is left, two are linked when <see cref="TransferRoutes.Certain"/> says so. Everything else either could belong to must be as good: in that same account, and with the same words, or words known to go there where
    /// this one's are too. Which of those it is then changes nothing that counts.
    /// The nearest dates come first, and each pair that is made may settle another.
    /// </summary>
    /// <remarks>Sides that are alike are held against the others once and not each: a thousand equal amounts out and as many in are a million pairs.</remarks>
    /// <returns>The pairs, and every side that could still belong to one that wasn't made.</returns>
    public static (IReadOnlyList<LearntPair> Pairs, IReadOnlySet<Guid> Open) Pair(IEnumerable<TransferSide> sides, TransferRoutes routes, int daysApart, LongWork? work = null)
    {
        work ??= new();
        var pairs = new List<LearntPair>();
        var open = new HashSet<Guid>();
        var known = routes.KnownWords();
        foreach (var same in sides.Where(s => s.AmountCents != 0).GroupBy(s => Math.Abs(s.AmountCents)))
        {
            var alike = same.GroupBy(s => (s.AccountId, MoneyIn: s.AmountCents > 0, s.Date, s.WaitsFor, IsBarred: s.Refused || routes.InDoubt(s), Words: known.Contains(s.Words) ? s.Words : null))
                .Select(g => new Alike(g, g.Key.IsBarred)).OrderBy(a => a.Like.Date).ToList();
            var ways = Ways(alike, routes, daysApart, work);
            Link([.. ways.Where(w => w.IsKnown && !w.Out.IsBarred && !w.In.IsBarred)], routes, pairs, work);
            foreach (var one in alike.Where(a => a.Ways.Exists(w => w.IsOpen))) open.UnionWith(one.OpenIds());
        }

        return (pairs, open);
    }

    private static void Link(IReadOnlyList<Way> ways, TransferRoutes routes, List<LearntPair> pairs, LongWork work)
    {
        var turns = ways.GroupBy(w => (w.Days, w.Out.Like.Date)).OrderBy(g => g.Key.Days).ThenBy(g => g.Key.Date).Select(g => g.ToList()).ToList();
        // Goes on each time that something which was in the way is gone.
        var changes = 0;
        // First all of them, then those whose rivals a pair took away.
        HashSet<Alike>? beside = null;
        while (beside is not { Count: 0 })
        {
            var next = new HashSet<Alike>();
            foreach (var turn in turns)
            {
                var these = beside is null ? turn : turn.FindAll(w => beside.Contains(w.Out) || beside.Contains(w.In));
                Guid? last = null;
                while (Next(these, last) is { } found)
                {
                    var (way, paid, got) = found;
                    var (outgoing, incoming) = (way.Out.At(paid)!, way.In.At(got)!);
                    // Both, whatever the first says.
                    if (way.Out.Take(paid) | way.In.Take(got)) changes++;
                    pairs.Add(new(outgoing.Id, incoming.Id, way.OutGoes ? routes.Why(outgoing, incoming.AccountId) : routes.Why(incoming, outgoing.AccountId)));
                    foreach (var one in new[] { way.Out, way.In })
                    {
                        foreach (var neighbour in one.Ways)
                        {
                            work.Step();
                            if (neighbour.Other(one).Left > 0) next.Add(neighbour.Other(one));
                        }
                    }

                    last = outgoing.Id;
                }
            }

            beside = next;
        }

        // The next that went out, by its id, with the first that it can be linked to.
        (Way Way, int Out, int In)? Next(List<Way> these, Guid? after)
        {
            (Way Way, int Out, int In)? found = null;
            var (paid, got) = (Guid.Empty, Guid.Empty);
            foreach (var way in these)
            {
                work.Step();
                if (!way.IsOpen || !IsSure(way)) continue;
                var (o, i) = (way.Out.First(after), way.In.First());
                if (way.Out.At(o) is not { } outgoing) continue;
                var incoming = way.In.At(i)!;
                if (found is not null && (outgoing.Id.CompareTo(paid), incoming.Id.CompareTo(got)) is not (< 0, _) and not (0, < 0)) continue;
                (found, paid, got) = ((way, o, i), outgoing.Id, incoming.Id);
            }

            return found;
        }

        bool IsSure(Way way)
        {
            if (way.Sure.At != changes) way.Sure = (changes, IsOnly(way, way.Out, work) && IsOnly(way, way.In, work));
            return way.Sure.Is;
        }
    }

    private static List<Way> Ways(List<Alike> alike, TransferRoutes routes, int daysApart, LongWork work)
    {
        var ways = new List<Way>();
        var received = alike.Where(a => a.Like.AmountCents > 0).ToList();
        var first = 0;
        foreach (var outgoing in alike.Where(a => a.Like.AmountCents < 0))
        {
            while (first < received.Count && received[first].Like.Date.DayNumber < outgoing.Like.Date.DayNumber - daysApart) first++;
            for (var i = first; i < received.Count && received[i].Like.Date.DayNumber <= outgoing.Like.Date.DayNumber + daysApart; i++)
            {
                work.Step();
                var (paid, got) = (outgoing.Like, received[i].Like);
                if (paid.AccountId == got.AccountId || (paid.WaitsFor ?? got.AccountId) != got.AccountId || (got.WaitsFor ?? paid.AccountId) != paid.AccountId) continue;
                if (outgoing.IsWaiting && received[i].IsWaiting) continue; // Two marks that may be one payment are a person's to join.
                var elsewhere = routes.Never(paid, got.AccountId) || routes.Never(got, paid.AccountId);
                // Whatever its words say, it may be what a waiting side waits for: it stands in the way of others, and only a person links it.
                if (elsewhere && !outgoing.IsWaiting && !received[i].IsWaiting) continue;
                var (goes, comes) = (routes.Goes(paid, got.AccountId), routes.Goes(got, paid.AccountId));
                var way = new Way(outgoing, received[i], goes, comes, !elsewhere && routes.Certain(paid, got));
                ways.Add(way);
                outgoing.Ways.Add(way);
                received[i].Ways.Add(way);
            }
        }

        return ways;
    }

    /// <summary>Whether everything else that a side could belong to is as good as this.</summary>
    private static bool IsOnly(Way way, Alike one, LongWork work)
    {
        var other = way.Other(one);
        foreach (var also in one.Ways)
        {
            work.Step();
            var rival = also.Other(one);
            if (rival.Left == 0) continue;
            // The other itself is among them: when those left of it say different things, they are each other's rivals.
            if (rival.IsBarred || rival.IsWaiting != other.IsWaiting || rival.Like.AccountId != other.Like.AccountId
                || !(rival.SaysTheSame(other) || (also.Goes(rival) && way.Goes(other)))) return false;
        }

        return true;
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
