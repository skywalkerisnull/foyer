using System.Collections;

namespace Prospera.Server.Transactions;

/// <summary>A purchase a payment could have been for. A refund takes some off: its cents are negative.</summary>
public sealed record FitCandidate(Guid Id, DateOnly Date, long Cents, bool AlreadyTheirs = false);

/// <summary>What the search found.</summary>
/// <param name="Sets">The sets that come to the payment exactly, likeliest first, five at most.</param>
/// <param name="Count">How many there are; never more than <see cref="PaymentFits.CountMost"/>, which stands for that many or more.</param>
/// <param name="Finished">Whether every purchase and every total was looked at, so that one set found is the only one.</param>
/// <param name="Unlikely">Whether so few totals are near the payment that one set that comes to it is hardly there by chance.</param>
public sealed record FoundFits(IReadOnlyList<IReadOnlyList<FitCandidate>> Sets, int Count, bool Finished, bool Unlikely)
{
    /// <summary>The set that fits, when it is certainly the only one.</summary>
    public IReadOnlyList<FitCandidate>? Only => Finished && Count == 1 ? Sets[0] : null;
}

/// <summary>
/// Finds which purchases come to a payment, to the cent. It fills a table of the totals they can make instead of trying each set, so its work and memory
/// have a ceiling whatever the amounts are.
/// </summary>
public static class PaymentFits
{
    public const int CandidatesMost = 40;
    public const long CentsMost = 20_000_00;
    public const int CountMost = 100;
    public const int SetsMost = 5;

    /// <summary>How far either side of the payment the totals are counted, to say how likely one fits by chance.</summary>
    private const int NearPercent = 20;
    /// <summary>Of so many cent amounts near the payment, fewer than one may be a total that the purchases can make.</summary>
    public const int ChanceOneIn = 100;
    /// <summary>
    /// The same for the other totals that end in the payment's own cents, and the amounts that do. Prices end alike, and so do their totals: where everything
    /// is whole dollars, a hundredth of all amounts is all of those that a payment can be.
    /// </summary>
    public const int AlikeOneIn = 50;

    public static FoundFits Find(long paymentCents, IReadOnlyCollection<FitCandidate> candidates)
    {
        var finished = candidates.Count <= CandidatesMost;
        // The newest, when there are too many.
        var items = candidates.Where(c => c.Cents != 0).OrderByDescending(c => c.Date).ThenBy(c => c.Id).Take(CandidatesMost).ToArray();
        // Every refund is taken as in the set to begin with, and leaving it out puts it back: so every step adds, and nothing is below nothing.
        var refunds = items.Where(c => c.Cents < 0).Sum(c => -c.Cents);
        if (paymentCents is <= 0 or > CentsMost || refunds > CentsMost) return new([], 0, false, false);
        var target = (int)(paymentCents + refunds);
        // The totals are followed a little past the payment, to see how many there are around it.
        var (low, high) = ((int)(((paymentCents * (100 - NearPercent)) + 99) / 100), (int)(paymentCents * (100 + NearPercent) / 100));
        var most = (int)(high + refunds);

        // Which totals the items from each one on can make, and how many sets make each total.
        var reach = new BitArray[items.Length + 1];
        reach[items.Length] = new(most + 1) { [0] = true };
        var ways = new byte[target + 1];
        ways[0] = 1;
        for (var i = items.Length - 1; i >= 0; i--)
        {
            var step = Math.Abs(items[i].Cents);
            reach[i] = new(reach[i + 1]);
            if (step > most) continue;
            reach[i].LeftShift((int)step).Or(reach[i + 1]);
            for (var total = target; total >= step; total--) ways[total] = (byte)Math.Min(CountMost, ways[total] + ways[total - step]);
        }

        var sets = new List<IReadOnlyList<FitCandidate>>();
        var chosen = new List<FitCandidate>();
        Walk(0, target);
        return new([.. sets.OrderByDescending(s => s.Count(c => c.AlreadyTheirs) / (double)s.Count).ThenBy(Gaps).ThenBy(s => s.Count).ThenBy(s => string.Join(' ', s.Select(c => c.Id))).Take(SetsMost)],
            ways[target], finished, IsUnlikely());

        // Whether so few of the amounts around the payment are totals that one of them is hardly there by chance.
        bool IsUnlikely()
        {
            var (near, alike) = (0L, 0L);
            for (var total = low; total <= high; total++)
            {
                if (!reach[0][(int)(total + refunds)]) continue;
                near++;
                if (total != paymentCents && (total - paymentCents) % 100 == 0) alike++;
            }

            var amounts = high - low + 1L;
            return near * ChanceOneIn < amounts && alike * AlikeOneIn * 100 < amounts;
        }

        // Only goes where a set is certain to be found, so each takes as many steps as there are items.
        void Walk(int at, int left)
        {
            if (sets.Count == CountMost || !reach[at][left]) return;
            if (at == items.Length)
            {
                sets.Add([.. chosen.OrderBy(c => c.Date).ThenBy(c => c.Id)]);
                return;
            }

            var step = Math.Abs(items[at].Cents);
            foreach (var taken in new[] { true, false })
            {
                if (taken && step > left) continue;
                // Taking a step with a refund leaves it out.
                var within = taken == items[at].Cents > 0;
                if (within) chosen.Add(items[at]);
                Walk(at + 1, taken ? left - (int)step : left);
                if (within) chosen.RemoveAt(chosen.Count - 1);
            }
        }

        // How many other purchases lie between a set's first and last.
        int Gaps(IReadOnlyList<FitCandidate> set)
        {
            var places = set.Select(c => Array.IndexOf(items, c)).ToList();
            return places.Max() - places.Min() + 1 - set.Count;
        }
    }
}
