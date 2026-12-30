using System.Globalization;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>What keeps a transaction from being paired as passed straight through.</summary>
internal enum ThroughHold
{
    None,
    /// <summary>A person undid a pair or a transfer of it, so it is only ever asked about.</summary>
    Undone,
    /// <summary>
    /// It is something else already: a transfer, sorted or answered by someone, what pays a recurring item, what may be a transfer with another account, or a refund. It is never offered, and still
    /// stands in the way of what it could be the other side of.
    /// </summary>
    Taken,
}

/// <summary>A transaction on an account that holds cash.</summary>
/// <param name="Description">As the bank wrote it: capitals tell the sender's name from the rest.</param>
/// <param name="IsRegular">Whether it says that it is pay, or comes as something recurring does. The words of a recurring item can fit what isn't one of its dates.</param>
internal sealed record ThroughRow(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string Description, ThroughHold Hold = ThroughHold.None, bool IsRegular = false);

/// <summary>Why a pair is asked about and not made by itself.</summary>
internal enum ThroughDoubt
{
    /// <summary>Nothing: it is certain.</summary>
    None,
    /// <summary>Only the amount and the days say it: their words have nothing in common that says something.</summary>
    NoOtherSign,
    /// <summary>It left the day before it came in, as when somebody is paid back. Nothing else speaks against it.</summary>
    DayBefore,
    /// <summary>The same amount came in or went out on another day as well, as a regular contribution and regular savings do.</summary>
    Repeats,
    /// <summary>What came in is pay, or fits something recurring: income, whatever left the same day.</summary>
    Pay,
    /// <summary>It left more than a day before it came in, or they are further apart than usual.</summary>
    Days,
    /// <summary>The bank doesn't say that somebody sent it.</summary>
    HowItLeft,
    /// <summary>Another transaction fits one of them too.</summary>
    Several,
    /// <summary>A person undid the pair.</summary>
    Undone,
}

/// <summary>Money that came into an account and the same amount that left it.</summary>
/// <param name="Reason">What makes it certain, in words to show; empty when it isn't.</param>
/// <param name="FitsWell">Whether there is enough to go by for it to start ticked. One that is certain may still be too new.</param>
/// <param name="Sender">Who sent it, as the bank writes the name; empty when that isn't known.</param>
internal sealed record ThroughPair(Guid OutId, Guid InId, ThroughDoubt Doubt, string Reason = "", bool FitsWell = false, string Sender = "")
{
    public bool IsCertain => Doubt == ThroughDoubt.None;
    /// <summary>Whether it starts ticked where a person is asked about many at once.</summary>
    public bool IsLikely => FitsWell;
}

/// <summary>
/// Finds money that only passed through an account: it came in from someone and the same amount was sent on. A purchase and its refund have equal amounts on one account as well. They are told apart by
/// how the money left (a card's purchase is never paired), by the order (a refund comes after), by what says it is a refund, and by words shared with what isn't plainly a transfer.
/// </summary>
internal static class StraightThroughMatcher
{
    /// <summary>How many days of records there must be after one before it starts ticked: by then a monthly payment has come again.</summary>
    public const int DaysToTell = 35;

    /// <summary>The pairs to make or ask about, each transaction in one at most: the certain ones first, then the likeliest.</summary>
    /// <param name="rows">Everything on the accounts, whatever it is by now.</param>
    /// <param name="daysApart">How far apart the two may be, as the home chose. Further than usual is only asked.</param>
    /// <param name="newest">The last day of each account's records.</param>
    /// <param name="onlyCertain">Only the certain ones, which are what is done without asking. Nothing else fits either side of one, so equal amounts by the thousand take no longer.</param>
    /// <param name="work">Counts what it looks at, and stops it.</param>
    public static IReadOnlyList<ThroughPair> Find(
        IReadOnlyList<ThroughRow> rows, StraightThroughWords words, int daysApart, IReadOnlyDictionary<Guid, DateOnly> newest, bool onlyCertain = false, LongWork? work = null)
    {
        work ??= new();
        var usual = TransferRules.Usually.DaysApart;
        var byId = rows.ToDictionary(r => r.Id);
        // In the order of their days, as every pair asks what is near.
        var alike = rows.Where(r => r.AmountCents != 0).GroupBy(r => (r.AccountId, r.AmountCents)).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date).ToArray());
        // What fits further away than was asked for still makes one unclear.
        var reach = Math.Max(daysApart, usual);
        var found = new List<(ThroughPair Pair, int Days)>();
        foreach (var arrived in rows.Where(r => r.AmountCents > 0 && r.Hold != ThroughHold.Taken && !StraightThroughWords.SaysRefund(r.Description)))
        {
            work.Step();
            if (onlyCertain && Near(arrived, -arrived.AmountCents) != 1) continue;
            foreach (var left in Within(arrived, -arrived.AmountCents, daysApart))
            {
                work.Step();
                if (left.Hold == ThroughHold.Taken) continue;
                var days = left.Date.DayNumber - arrived.Date.DayNumber;
                var how = StraightThroughWords.Of(left.Description);
                if (how == Leaving.Bought) continue;
                // A shop's money back: it came after, or says the same as what was paid.
                if (how == Leaving.Unclear && (days < 0 || SaysTheSame(arrived, left))) continue;
                var (doubt, reason) = Judge(arrived, left, days, how);
                if (onlyCertain && doubt != ThroughDoubt.None) continue;
                found.Add((new(left.Id, arrived.Id, doubt, reason, doubt is ThroughDoubt.None or ThroughDoubt.NoOtherSign && FitsWell(arrived, left), words.SenderOf(arrived.Description) ?? ""), Math.Abs(days)));
            }
        }

        // The likeliest take their transactions first, and make way only where that lets one more pair be made.
        var inOrder = found.OrderBy(f => f.Pair.Doubt).ThenByDescending(f => IsShared(f.Pair)).ThenBy(f => f.Days).ThenBy(f => f.Pair.OutId).ThenBy(f => f.Pair.InId).Select(f => f.Pair).ToList();
        var byIds = inOrder.ToDictionary(p => (p.OutId, p.InId));
        return [.. TransferMatcher.Most([.. inOrder.Select(p => new Suggestion(p.OutId, p.InId, p.IsCertain))]).Select(s => byIds[(s.OutId, s.InId)]).OrderBy(p => p.Doubt)];

        // A tick is one to trust: not before the records go on long enough for a monthly payment to have come again, whatever the words.
        bool FitsWell(ThroughRow arrived, ThroughRow left) => newest.TryGetValue(arrived.AccountId, out var last) && last.DayNumber - Math.Max(arrived.Date.DayNumber, left.Date.DayNumber) >= DaysToTell
            && (words.Shared(arrived.Description, left.Description) is not null || IsOnlyExplanation(arrived, left));

        // Nothing but the amount says it, so nothing else may explain that: money that is shared out comes in whole dollars, for a pot or for nothing that is said, or comes again.
        // Without knowing where the name ends, the name itself would look like something that is said.
        bool IsOnlyExplanation(ThroughRow arrived, ThroughRow left) => left.Date == arrived.Date && arrived.AmountCents % 100 != 0
            && words.SenderOf(arrived.Description) is not null && words.SaysWhatFor(arrived.Description) && words.SaysWhatFor(left.Description);

        (ThroughDoubt Doubt, string Reason) Judge(ThroughRow arrived, ThroughRow left, int days, Leaving how)
        {
            if (arrived.Hold == ThroughHold.Undone && left.Hold == ThroughHold.Undone) return (ThroughDoubt.Undone, "");
            if (Near(arrived, -arrived.AmountCents) > 1 || Near(left, -left.AmountCents) > 1) return (ThroughDoubt.Several, "");
            if (how != Leaving.Sent) return (ThroughDoubt.HowItLeft, "");
            if (days < -1 || days > usual) return (ThroughDoubt.Days, "");
            if (IsRepeated(arrived) || IsRepeated(left)) return (ThroughDoubt.Repeats, "");
            if (arrived.IsRegular || StraightThroughWords.SaysPay(arrived.Description)) return (ThroughDoubt.Pay, "");
            if (days < 0) return (ThroughDoubt.DayBefore, "");
            // Somebody undid a transfer of one of them, so it may well be this. A person says.
            if (arrived.Hold == ThroughHold.Undone || left.Hold == ThroughHold.Undone) return (ThroughDoubt.NoOtherSign, "");
            // Only what both say makes it certain. Who sent it doesn't, even where a person confirmed others: a sender also shares out money, which can be put by the same day.
            return words.Shared(arrived.Description, left.Description) is { } said ? (ThroughDoubt.None, $"both say {said[0]}{said[1..].ToLowerInvariant()}") : (ThroughDoubt.NoOtherSign, "");
        }

        int Near(ThroughRow row, long cents) => Within(row, cents, reach).Count;
        // As far back as the records go: some come every four months.
        bool IsRepeated(ThroughRow row) => alike[(row.AccountId, row.AmountCents)] is var all && (all[0].Date != row.Date || all[^1].Date != row.Date);

        ArraySegment<ThroughRow> Within(ThroughRow row, long cents, int apart)
        {
            if (!alike.TryGetValue((row.AccountId, cents), out var all)) return ArraySegment<ThroughRow>.Empty;
            var from = Before(all, row.Date.DayNumber - apart);
            return new(all, from, Before(all, row.Date.DayNumber + apart + 1) - from);
        }

        // How many there are before a day.
        static int Before(ThroughRow[] sorted, int day)
        {
            var (low, high) = (0, sorted.Length);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (sorted[middle].Date.DayNumber < day) low = middle + 1;
                else high = middle;
            }

            return low;
        }

        bool IsShared(ThroughPair pair) => words.Shared(byId[pair.InId].Description, byId[pair.OutId].Description) is not null;
    }

    /// <summary>
    /// Those of Prospera's own pairs that turn out to be regular: the same amount has come in on another day since, and gone out on another. The first of a new contribution, and of what is paid from
    /// it, looks like money that went straight through until the second.
    /// </summary>
    public static IReadOnlyList<ThroughPair> CameAgain(IReadOnlyList<ThroughRow> rows, IReadOnlyList<ThroughPair> made)
    {
        var (byId, alike) = (rows.ToDictionary(r => r.Id), rows.ToLookup(r => (r.AccountId, r.AmountCents)));
        return [.. made.Where(p => IsAgain(byId[p.InId]) && IsAgain(byId[p.OutId]))];

        bool IsAgain(ThroughRow row) => alike[(row.AccountId, row.AmountCents)].Any(o => o.Date != row.Date);
    }

    private static bool SaysTheSame(ThroughRow arrived, ThroughRow left)
    {
        var said = Telling(left.Description);
        return Telling(arrived.Description).Overlaps(said);

        static HashSet<string> Telling(string text) => [.. MatchText.From(text).Split(' ').Where(w => w.Length >= 4 && w.All(char.IsLetter))];
    }
}
