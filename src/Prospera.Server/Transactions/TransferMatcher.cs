namespace Prospera.Server.Transactions;

/// <summary>A transaction that isn't a transfer yet.</summary>
public sealed record Candidate(Guid Id, Guid AccountId, DateOnly Date, long AmountCents);

/// <summary>Two transactions that look like one transfer. It is unambiguous when neither is in another suggestion.</summary>
public sealed record Suggestion(Guid OutId, Guid InId, bool Unambiguous);

/// <summary>Finds pairs that look like transfers between accounts.</summary>
public static class TransferMatcher
{
    public const int MaxDaysApart = 3;

    /// <summary>Every pair with opposite amounts in different accounts, at most three days apart; the newest money out first.</summary>
    public static IReadOnlyList<Suggestion> Suggest(IReadOnlyList<Candidate> candidates)
    {
        var received = candidates.Where(c => c.AmountCents > 0).ToLookup(c => c.AmountCents);
        var pairs = candidates.Where(c => c.AmountCents < 0).OrderByDescending(c => c.Date).ThenBy(c => c.Id)
            .SelectMany(o => received[-o.AmountCents]
                .Where(i => i.AccountId != o.AccountId && Math.Abs(i.Date.DayNumber - o.Date.DayNumber) <= MaxDaysApart)
                .OrderBy(i => Math.Abs(i.Date.DayNumber - o.Date.DayNumber)).ThenBy(i => i.Id)
                .Select(i => (OutId: o.Id, InId: i.Id)))
            .ToList();
        var uses = pairs.SelectMany(p => new[] { p.OutId, p.InId }).CountBy(id => id).ToDictionary();
        return [.. pairs.Select(p => new Suggestion(p.OutId, p.InId, uses[p.OutId] == 1 && uses[p.InId] == 1))];
    }
}
