using Prospera.Server.Transactions;

namespace Prospera.UnitTests.OldWays;

/// <summary>How what went straight through was found while it compared everything with everything. It is here only to hold the way that replaced it against: both must say the same.</summary>
internal static class OldThrough
{
    public static IReadOnlyList<ThroughPair> Find(IReadOnlyList<ThroughRow> rows, StraightThroughWords words, int daysApart, IReadOnlyDictionary<Guid, DateOnly> newest)
    {
        var usual = TransferRules.Usually.DaysApart;
        var byId = rows.ToDictionary(r => r.Id);
        var alike = rows.Where(r => r.AmountCents != 0).ToLookup(r => (r.AccountId, r.AmountCents));
        // What fits further away than was asked for still makes one unclear.
        var reach = Math.Max(daysApart, usual);
        var found = new List<(ThroughPair Pair, int Days)>();
        foreach (var arrived in rows.Where(r => r.AmountCents > 0 && r.Hold != ThroughHold.Taken && !StraightThroughWords.SaysRefund(r.Description)))
        {
            foreach (var left in alike[(arrived.AccountId, -arrived.AmountCents)].Where(o => o.Hold != ThroughHold.Taken))
            {
                var days = left.Date.DayNumber - arrived.Date.DayNumber;
                if (Math.Abs(days) > daysApart) continue;
                var how = StraightThroughWords.Of(left.Description);
                if (how == Leaving.Bought) continue;
                // A shop's money back: it came after, or says the same as what was paid.
                if (how == Leaving.Unclear && (days < 0 || SaysTheSame(arrived, left))) continue;
                var (doubt, reason) = Judge(arrived, left, days, how);
                found.Add((new(left.Id, arrived.Id, doubt, reason, doubt is ThroughDoubt.None or ThroughDoubt.NoOtherSign && FitsWell(arrived, left), words.SenderOf(arrived.Description) ?? ""), Math.Abs(days)));
            }
        }

        // The likeliest take their transactions first, and make way only where that lets one more pair be made.
        var inOrder = found.OrderBy(f => f.Pair.Doubt).ThenByDescending(f => IsShared(f.Pair)).ThenBy(f => f.Days).ThenBy(f => f.Pair.OutId).ThenBy(f => f.Pair.InId).Select(f => f.Pair).ToList();
        var byIds = inOrder.ToDictionary(p => (p.OutId, p.InId));
        return [.. TransferMatcher.Most([.. inOrder.Select(p => new Suggestion(p.OutId, p.InId, p.IsCertain))]).Select(s => byIds[(s.OutId, s.InId)]).OrderBy(p => p.Doubt)];

        // A tick is one to trust: not before the records go on long enough for a monthly payment to have come again, whatever the words.
        bool FitsWell(ThroughRow arrived, ThroughRow left) => newest.TryGetValue(arrived.AccountId, out var last) && last.DayNumber - Math.Max(arrived.Date.DayNumber, left.Date.DayNumber) >= StraightThroughMatcher.DaysToTell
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

        int Near(ThroughRow row, long cents) => alike[(row.AccountId, cents)].Count(o => Math.Abs(o.Date.DayNumber - row.Date.DayNumber) <= reach);
        bool IsRepeated(ThroughRow row) => alike[(row.AccountId, row.AmountCents)].Any(o => o.Date != row.Date); // As far back as the records go: some come every four months.

        bool IsShared(ThroughPair pair) => words.Shared(byId[pair.InId].Description, byId[pair.OutId].Description) is not null;
    }
    private static bool SaysTheSame(ThroughRow arrived, ThroughRow left)
    {
        var said = Telling(left.Description);
        return Telling(arrived.Description).Overlaps(said);

        static HashSet<string> Telling(string text) => [.. MatchText.From(text).Split(' ').Where(w => w.Length >= 4 && w.All(char.IsLetter))];
    }
}
