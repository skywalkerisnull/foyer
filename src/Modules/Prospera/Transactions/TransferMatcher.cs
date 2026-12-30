using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>A transaction that isn't a transfer between two accounts yet.</summary>
/// <param name="Undone">Whether a person undid a link of it.</param>
/// <param name="Sorted">Whether a person chose its category.</param>
/// <param name="Passed">Whether it was zeroed out as gone straight through its account. The real transfer wins, so it can be the side of one all the same.</param>
/// <param name="PassedByPerson">Whether a person said so, who is then asked.</param>
public sealed record Candidate(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, bool Undone = false, bool Sorted = false, bool Passed = false, bool PassedByPerson = false);

/// <summary>
/// Two transactions that look like one transfer. It is unambiguous when neither is in another suggestion, and nobody undid a
/// link of either.
/// </summary>
/// <param name="Undone">Whether a person undid a link of either, so only a person links them again.</param>
/// <param name="Sorted">Whether a person chose a category for both.</param>
public sealed record Suggestion(Guid OutId, Guid InId, bool Unambiguous, bool Undone = false, bool Sorted = false)
{
    /// <summary>Whether nobody has said yet that it isn't a transfer. The budget and the money flow warn of these alone.</summary>
    public bool IsOpen => !Undone && !Sorted;
}

/// <summary>Suggestions that share transactions, so not all of them can be right.</summary>
public sealed record SuggestionGroup(IReadOnlySet<Guid> Outs, IReadOnlySet<Guid> Ins)
{
    /// <summary>How many transfers there can be among them.</summary>
    public int Count => Math.Min(Outs.Count, Ins.Count);
}

/// <summary>What <see cref="TransferMatcher.Suggest"/> finds, without every pair of it.</summary>
/// <param name="All">Every transaction that is in a suggestion.</param>
/// <param name="Clear">The unambiguous ones, in their order.</param>
public sealed record SuggestedSides(IReadOnlySet<Guid> All, IReadOnlyList<Suggestion> Clear);

/// <summary>Finds pairs that look like transfers between accounts.</summary>
public static class TransferMatcher
{
    /// <summary>
    /// Every pair with opposite amounts in different accounts, at most so many days apart; the newest money out first. One further apart than usual is never unambiguous: those are confirmed one at a
    /// time, as each teaches where such words go.
    /// </summary>
    /// <param name="candidates">What isn't a transfer yet.</param>
    /// <param name="daysApart">How far apart the two may be.</param>
    /// <param name="rivalDays">In how many days another that fits makes one ambiguous, when that is more.</param>
    public static IReadOnlyList<Suggestion> Suggest(IReadOnlyList<Candidate> candidates, int daysApart, int rivalDays = 0)
    {
        var received = candidates.Where(c => c.AmountCents > 0).ToLookup(c => c.AmountCents);
        var pairs = candidates.Where(c => c.AmountCents < 0).OrderByDescending(c => c.Date).ThenBy(c => c.Id)
            .SelectMany(o => received[-o.AmountCents]
                // Whoever gives a later one a category has said that what was zeroed out was right.
                .Where(i => i.AccountId != o.AccountId && !(o.Passed && i.Sorted) && !(i.Passed && o.Sorted) && Math.Abs(i.Date.DayNumber - o.Date.DayNumber) <= Math.Max(daysApart, rivalDays))
                .OrderBy(i => Math.Abs(i.Date.DayNumber - o.Date.DayNumber)).ThenBy(i => i.Id)
                .Select(i => (Out: o, In: i)))
            .ToList();
        var uses = pairs.SelectMany(p => new[] { p.Out.Id, p.In.Id }).CountBy(id => id).ToDictionary();
        return
        [
            .. pairs.Where(p => Math.Abs(p.In.Date.DayNumber - p.Out.Date.DayNumber) <= daysApart).Select(p => new Suggestion(
                p.Out.Id, p.In.Id, Math.Abs(p.In.Date.DayNumber - p.Out.Date.DayNumber) <= TransferRules.Usually.DaysApart && uses[p.Out.Id] == 1 && uses[p.In.Id] == 1 && !p.Out.Undone && !p.In.Undone && !p.Out.PassedByPerson && !p.In.PassedByPerson, p.Out.Undone || p.In.Undone, p.Out.Sorted && p.In.Sorted)),
        ];
    }

    /// <summary>
    /// Which transactions <see cref="Suggest"/> has in a pair, and the unambiguous pairs, for what is done without asking. Those that are alike are counted together, and the pairs aren't written out: of
    /// a thousand equal amounts out and as many in there are a million, and none of them is clear.
    /// </summary>
    public static SuggestedSides Sides(IReadOnlyList<Candidate> candidates, int daysApart, LongWork work)
    {
        var (all, clear) = (new HashSet<Guid>(), new List<(Candidate Out, Candidate In)>());
        foreach (var same in candidates.Where(c => c.AmountCents != 0).GroupBy(c => Math.Abs(c.AmountCents)))
        {
            var alike = same.GroupBy(c => (c.AmountCents > 0, c.AccountId, c.Date, c.Passed, c.Sorted)).Select(g => new Alike(g.First(), [.. g])).OrderBy(a => a.Like.Date).ToList();
            var received = alike.Where(a => a.Like.AmountCents > 0).ToList();
            var first = 0;
            foreach (var paid in alike.Where(a => a.Like.AmountCents < 0))
            {
                while (first < received.Count && received[first].Like.Date.DayNumber < paid.Like.Date.DayNumber - daysApart) first++;
                for (var i = first; i < received.Count && received[i].Like.Date.DayNumber <= paid.Like.Date.DayNumber + daysApart; i++)
                {
                    work.Step();
                    var (o, got) = (paid.Like, received[i]);
                    if (got.Like.AccountId == o.AccountId || (o.Passed && got.Like.Sorted) || (got.Like.Passed && o.Sorted)) continue;
                    (paid.Uses, paid.Last) = (paid.Uses + got.Rows.Count, got);
                    got.Uses += paid.Rows.Count;
                }
            }

            foreach (var one in alike.Where(a => a.Uses > 0)) all.UnionWith(one.Rows.Select(r => r.Id));
            clear.AddRange(alike.Where(a => a is { Uses: 1, Last.Uses: 1 }).Select(a => (a.Rows[0], a.Last!.Rows[0])));
        }

        return new(all,
        [
            .. clear.Where(p => Math.Abs(p.In.Date.DayNumber - p.Out.Date.DayNumber) <= TransferRules.Usually.DaysApart && p is { Out: { Undone: false, PassedByPerson: false }, In: { Undone: false, PassedByPerson: false } })
                .OrderByDescending(p => p.Out.Date).ThenBy(p => p.Out.Id).Select(p => new Suggestion(p.Out.Id, p.In.Id, true, false, p.Out.Sorted && p.In.Sorted)),
        ]);
    }

    /// <summary>Transactions that fit the same others.</summary>
    private sealed class Alike(Candidate like, IReadOnlyList<Candidate> rows)
    {
        public Candidate Like { get; } = like;
        public IReadOnlyList<Candidate> Rows { get; } = rows;
        /// <summary>How many fit each of them.</summary>
        public int Uses { get; set; }
        /// <summary>For what went out, what came in that fits; the last of them.</summary>
        public Alike? Last { get; set; }
    }

    private const int MostTried = 500;

    /// <summary>
    /// As many of the suggestions as can be right at once, each transaction in one at most. Of two equal amounts out and two in, which went where can't be
    /// told, but there were two transfers; of two out and one in, one.
    /// </summary>
    /// <remarks>Of a great many equal ones it can be a few short, as it only looks so far.</remarks>
    public static IReadOnlyList<Suggestion> Most(IReadOnlyList<Suggestion> suggestions)
    {
        var byOut = suggestions.ToLookup(s => s.OutId);
        var taken = new Dictionary<Guid, Suggestion>();
        foreach (var one in suggestions.Select(s => s.OutId).Distinct()) Place(one, []);
        return [.. taken.Values];

        bool Place(Guid id, HashSet<Guid> tried)
        {
            foreach (var each in byOut[id])
            {
                if (tried.Count >= MostTried || !tried.Add(each.InId) || (taken.TryGetValue(each.InId, out var had) && !Place(had.OutId, tried))) continue;
                taken[each.InId] = each;
                return true;
            }

            return false;
        }
    }

    /// <summary>The suggestions that share transactions, together: every one is in one group.</summary>
    public static IReadOnlyList<SuggestionGroup> Groups(IEnumerable<Suggestion> suggestions)
    {
        var groups = new Dictionary<Guid, (HashSet<Guid> Outs, HashSet<Guid> Ins)>();
        foreach (var (outId, inId, _, _, _) in suggestions)
        {
            var (a, b) = (groups.GetValueOrDefault(outId), groups.GetValueOrDefault(inId));
            var group = a.Outs is not null ? a : b.Outs is not null ? b : ([], []);
            if (a.Outs is not null && b.Outs is not null && a.Outs != b.Outs)
            {
                group.Outs.UnionWith(b.Outs);
                group.Ins.UnionWith(b.Ins);
                foreach (var id in b.Outs.Concat(b.Ins)) groups[id] = group;
            }

            group.Outs.Add(outId);
            group.Ins.Add(inId);
            (groups[outId], groups[inId]) = (group, group);
        }

        return [.. groups.Values.DistinctBy(g => g.Outs).Select(g => new SuggestionGroup(g.Outs, g.Ins))];
    }
}
