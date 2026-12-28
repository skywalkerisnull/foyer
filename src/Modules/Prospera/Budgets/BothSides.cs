using Prospera.Server.Transactions;

namespace Prospera.Server.Budgets;

/// <summary>A transaction that was marked as a transfer to or from an account, without the transaction there.</summary>
/// <param name="On">The bank's date for it.</param>
/// <param name="Cents">How much; positive.</param>
/// <param name="From">The account the money left, by what was marked.</param>
/// <param name="To">The account it reached.</param>
/// <param name="Arrived">Whether it is on the account the money reached.</param>
public sealed record MarkedSide(Guid Id, DateOnly On, long Cents, Guid From, Guid To, bool Arrived);

/// <summary>Money that moved from one account to another once, by one or both of their records.</summary>
/// <param name="Left">Where it left; null when only its arrival is marked.</param>
/// <param name="Arrived">Where it arrived, and how much of each transaction there is part of it.</param>
/// <param name="Cents">How much moved, without a fee that was kept on the way.</param>
/// <param name="WaitingCents">How much of that has left and isn't marked as arrived anywhere.</param>
public sealed record MarkedMove(MarkedSide? Left, IReadOnlyList<(MarkedSide Side, long Cents)> Arrived, Guid From, Guid To, long Cents, long FeeCents, long WaitingCents)
{
    /// <summary>The first day either bank shows it.</summary>
    public DateOnly On => Arrived.Select(a => a.Side.On).Concat(Left is null ? [] : [Left.On]).Min();
}

/// <summary>
/// Puts together what was marked as a transfer on two accounts, so that one payment isn't taken for two. A payment can arrive in several parts, a little
/// less can arrive than left, and part of it can reach another account than was marked where it left. The order of the rows changes nothing.
/// </summary>
/// <remarks>
/// First each payment is given an arrival of its own amount, then one of nearly that amount. What is left is shared out so that as much as possible of what
/// arrived belongs to something that left. That is what keeps the total right: when every side is marked, it is never more than what left. Then what arrived
/// is another payment after all when most of it still has nothing that left.
/// </remarks>
public static class BothSides
{
    /// <summary>Two banks can date one payment a day apart the wrong way round.</summary>
    private const int EarlyDays = 1;

    /// <summary>What moved, by what was marked.</summary>
    /// <param name="rules">How many days after it left money may arrive, and how little that didn't is a fee. More than that is still to arrive.</param>
    public static IReadOnlyList<MarkedMove> Join(IEnumerable<MarkedSide> sides, TransferRules rules) =>
        [.. sides.GroupBy(s => s.From).OrderBy(g => g.Key).SelectMany(g => new Matching([.. InOrder(g.Where(s => !s.Arrived))], [.. InOrder(g.Where(s => s.Arrived))], rules).Moves())];

    private static IEnumerable<MarkedSide> InOrder(IEnumerable<MarkedSide> sides) => sides.OrderBy(s => s.On).ThenBy(s => s.Cents).ThenBy(s => s.Id);

    /// <summary>The payments that left one account, and what arrived from it.</summary>
    private sealed class Matching(MarkedSide[] left, MarkedSide[] arrived, TransferRules rules)
    {
        private readonly long[] leftOver = [.. left.Select(o => o.Cents)], arrivedOver = [.. arrived.Select(i => i.Cents)];
        /// <summary>The arrivals that belong to nothing that left.</summary>
        private readonly bool[] apart = new bool[arrived.Length];
        /// <summary>The arrivals in the days each payment may take: few of them, however many there are.</summary>
        private readonly int[][] days = [.. left.Select(o => Between(arrived, o.On.AddDays(-EarlyDays), o.On.AddDays(rules.WaitingDays)))];
        /// <summary>How much of each payment each arrival is.</summary>
        private readonly SortedDictionary<int, long>[] parts = [.. left.Select(_ => new SortedDictionary<int, long>())];

        public IEnumerable<MarkedMove> Moves()
        {
            // In date order, which pairs the most of them, since each may take equally long.
            foreach (var (o, i) in Pairs(Marked).Where(p => left[p.Out].Cents == arrived[p.In].Cents)) TakeWhole(o, i);
            foreach (var (o, i) in Pairs(Marked).Where(p => left[p.Out].Cents > arrived[p.In].Cents && IsFee(p.Out, left[p.Out].Cents - arrived[p.In].Cents))
                .OrderBy(p => left[p.Out].Cents - arrived[p.In].Cents).ThenBy(p => Math.Abs(DaysTaken(p.Out, p.In))).ToList())
            {
                TakeWhole(o, i);
            }

            Share(Marked);
            // Only a payment that something was marked to arrive from can have gone to more than one account.
            var several = left.Select((_, o) => days[o].Any(i => Marked(o, i))).ToArray();
            foreach (var (o, i) in Pairs((o, i) => several[o] && Near(o, i)))
            {
                if (IsWaiting(o) && leftOver[o] == arrivedOver[i]) Take(o, i, leftOver[o]);
            }

            Share((o, i) => several[o] && Near(o, i));

            // What looked like a fee was a small part that arrived apart, when there is one that nothing else explains.
            foreach (var (o, i) in Pairs((o, i) => several[o] && Near(o, i)).OrderBy(p => leftOver[p.Out] != arrived[p.In].Cents).ThenBy(p => left[p.Out].To != arrived[p.In].To).ToList())
            {
                if (arrivedOver[i] == arrived[i].Cents && arrivedOver[i] <= leftOver[o]) Take(o, i, arrivedOver[i]);
            }

            PartUnlike(several);

            for (var o = 0; o < left.Length; o++)
            {
                var waiting = IsWaiting(o) ? leftOver[o] : 0;
                var kept = leftOver[o] - waiting;
                var reached = parts[o].Select(p => (Side: arrived[p.Key], Cents: p.Value)).ToLookup(p => p.Side.To);
                foreach (var to in reached.Select(r => r.Key).Append(left[o].To).Distinct().OrderBy(a => a != left[o].To).ThenBy(a => a))
                {
                    var (here, rest) = (reached[to].ToList(), to == left[o].To ? waiting : 0);
                    if (here.Count == 0 && rest == 0) continue;
                    yield return new(left[o], here, left[o].From, to, here.Sum(h => h.Cents) + rest, kept, rest);
                    kept = 0;
                }
            }

            for (var i = 0; i < arrived.Length; i++)
            {
                if (arrivedOver[i] > 0) yield return new(null, [(arrived[i], arrivedOver[i])], arrived[i].From, arrived[i].To, arrivedOver[i], 0, 0);
            }
        }

        /// <summary>
        /// An arrival of which less than half has left isn't the other side of what did, so it stands apart, and what left looks for another. A side nobody marked
        /// would otherwise hide a payment.
        /// </summary>
        private void PartUnlike(bool[] several)
        {
            for (var i = Unlike(); i >= 0; i = Unlike())
            {
                // What was taken for a fee can belong to it, too.
                Share((o, n) => several[o] && Near(o, n), i);
                if (!IsUnlike(i)) continue;
                apart[i] = true;
                foreach (var o in Enumerable.Range(0, left.Length).Where(o => parts[o].ContainsKey(i)))
                {
                    leftOver[o] += parts[o][i];
                    parts[o].Remove(i);
                }

                arrivedOver[i] = arrived[i].Cents;
                Share(Marked);
                Share((o, n) => several[o] && Near(o, n));
            }

            int Unlike() => Enumerable.Range(0, arrived.Length).Where(IsUnlike).FirstOrDefault(-1);
            bool IsUnlike(int i) => arrivedOver[i] < arrived[i].Cents && 2 * (arrived[i].Cents - arrivedOver[i]) < arrived[i].Cents;
        }

        private int DaysTaken(int o, int i) => arrived[i].On.DayNumber - left[o].On.DayNumber;
        private bool Near(int o, int i) => !apart[i] && DaysTaken(o, i) >= -EarlyDays && DaysTaken(o, i) <= rules.WaitingDays;
        private bool Marked(int o, int i) => left[o].To == arrived[i].To && Near(o, i);
        private bool IsFee(int o, long cents) => cents * rules.FeePart <= left[o].Cents;
        /// <summary>Whether more than a fee of it is still to arrive. Nothing of it having arrived, all of it is.</summary>
        private bool IsWaiting(int o) => leftOver[o] > 0 && !IsFee(o, leftOver[o]);

        private static int[] Between(MarkedSide[] arrived, DateOnly from, DateOnly to)
        {
            var (low, high) = (0, arrived.Length);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (arrived[middle].On < from) low = middle + 1;
                else high = middle;
            }

            while (high < arrived.Length && arrived[high].On <= to) high++;
            return [.. Enumerable.Range(low, high - low)];
        }

        private IEnumerable<(int Out, int In)> Pairs(Func<int, int, bool> may) =>
            Enumerable.Range(0, left.Length).SelectMany(o => days[o].Where(i => may(o, i)).Select(i => (o, i)));

        private void TakeWhole(int o, int i)
        {
            if (leftOver[o] == left[o].Cents && arrivedOver[i] == arrived[i].Cents) Take(o, i, arrived[i].Cents);
        }

        private void Take(int o, int i, long cents)
        {
            (leftOver[o], arrivedOver[i]) = (leftOver[o] - cents, arrivedOver[i] - cents);
            Give(o, i, cents);
        }

        private void Give(int o, int i, long cents)
        {
            var now = parts[o].GetValueOrDefault(i) + cents;
            if (now == 0) parts[o].Remove(i);
            else parts[o][i] = now;
        }

        /// <summary>
        /// Shares out what is still to arrive over what arrived. Where the only arrival a payment could have is taken by another that could have a different
        /// one, they change over: the shortest such chain first, until there is none.
        /// </summary>
        /// <param name="only">The one arrival to fill, also from what was taken for a fee; null for all of them.</param>
        private void Share(Func<int, int, bool> may, int? only = null)
        {
            var reach = left.Select((_, o) => days[o].Where(i => may(o, i)).ToArray()).ToArray();
            for (var o = 0; o < left.Length; o++)
            {
                while ((only is null ? IsWaiting(o) : leftOver[o] > 0) && Chain(o, reach, only) is { } chain)
                {
                    var cents = Math.Min(leftOver[o], arrivedOver[chain[^1].In]);
                    for (var step = 1; step < chain.Count; step++) cents = Math.Min(cents, parts[chain[step].Out][chain[step - 1].In]);
                    for (var step = 0; step < chain.Count; step++)
                    {
                        if (step > 0) Give(chain[step].Out, chain[step - 1].In, -cents);
                        Give(chain[step].Out, chain[step].In, cents);
                    }

                    (leftOver[o], arrivedOver[chain[^1].In]) = (leftOver[o] - cents, arrivedOver[chain[^1].In] - cents);
                }
            }
        }

        /// <summary>From a payment to an arrival with something over: each takes an arrival from the next, and the last takes a free one.</summary>
        private List<(int Out, int In)>? Chain(int start, int[][] reach, int? only)
        {
            var (from, seen, queue) = (new Dictionary<int, (int Out, int Before)>(), new HashSet<int> { start }, new Queue<(int Out, int Before)>([(start, -1)]));
            while (queue.TryDequeue(out var at))
            {
                foreach (var i in reach[at.Out])
                {
                    if (!from.TryAdd(i, at)) continue;
                    if (arrivedOver[i] > 0 && (only ?? i) == i)
                    {
                        var chain = new List<(int, int)>();
                        for (var end = i; end >= 0; end = from[end].Before) chain.Insert(0, (from[end].Out, end));
                        return chain;
                    }

                    foreach (var other in Enumerable.Range(0, left.Length).Where(o => parts[o].ContainsKey(i) && seen.Add(o))) queue.Enqueue((other, i));
                }
            }

            return null;
        }
    }
}
