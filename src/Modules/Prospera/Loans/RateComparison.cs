using Prospera.Contracts.V1;

namespace Prospera.Server.Loans;

/// <summary>A rate in a loan's terms. Any of them may have been typed, so each counts as if it was.</summary>
internal readonly record struct EnteredRate(DateOnly From, int RateBp);

/// <summary>One date, with what the terms give then and what the bank does.</summary>
/// <param name="CurrentBp">Null when the loan has no rates.</param>
internal sealed record ComparedRate(DateOnly From, int? CurrentBp, int NotedBp, NotedEffect Effect, IReadOnlyList<int> Others, bool ByThen);

/// <summary>A loan's rates beside its bank's notes.</summary>
/// <param name="Lines">Each date in order.</param>
/// <param name="Typed">The loan's own, in date order.</param>
internal sealed record RateComparison(IReadOnlyList<ComparedRate> Lines, IReadOnlyList<EnteredRate> Typed)
{
    /// <summary>The loan's rates with some of the lines accepted. A typed one that differs stays unless its line is among them.</summary>
    public IReadOnlyList<EnteredRate> Taking(IEnumerable<ComparedRate> lines)
    {
        var taken = lines.ToList();
        return Join([.. Typed.Where(t => !taken.Exists(l => l.Effect == NotedEffect.Differs && l.From == t.From))], [.. taken.Select(l => new EnteredRate(l.From, l.NotedBp))]);
    }

    /// <param name="knownTo">The date of the loan's latest transaction. Notes say nothing of a rate typed from a later date.</param>
    public static RateComparison Of(IEnumerable<EnteredRate> entered, IReadOnlyList<NotedStep> noted, DateOnly knownTo)
    {
        var typed = entered.OrderBy(e => e.From).ToList();
        var differs = typed.Where(e => Differs(e, noted, knownTo)).ToHashSet();
        var keeping = Join(typed, [.. noted.Select(n => new EnteredRate(n.From, n.RateBp))]);

        var lines = noted.Select(n => new ComparedRate(n.From, RateOn(typed, n.From), n.RateBp,
            differs.Any(d => d.From == n.From) ? NotedEffect.Differs
                : keeping.Any(k => k.From == n.From) && typed.All(t => t.From != n.From) ? NotedEffect.Added : NotedEffect.Same, n.Others, n.ByThen)).ToList();
        lines.AddRange(typed.Where(t => noted.All(n => n.From != t.From) && (differs.Contains(t) || !keeping.Contains(t)))
            .Select(t => new ComparedRate(t.From, t.RateBp, NotedOn(noted, t.From)!.RateBp, differs.Contains(t) ? NotedEffect.Differs : NotedEffect.Joined, [], false)));
        return new([.. lines.OrderBy(l => l.From)], typed);
    }

    private static bool Differs(EnteredRate typed, IReadOnlyList<NotedStep> noted, DateOnly knownTo)
    {
        if (NotedOn(noted, typed.From) is not { } then || then.RateBp == typed.RateBp) return false;
        if (then.From == typed.From) return true;
        // The bank confirmed this rate later without saying since when, so the typed date may well be the one it began.
        if (noted.FirstOrDefault(n => n.From > typed.From) is { ByThen: true } next && next.RateBp == typed.RateBp) return false;
        return typed.From <= knownTo;
    }

    /// <summary>
    /// Both in date order, a typed one before a noted one of the same date. Of two in a row with the same rate the later goes, unless both
    /// were typed: those are as somebody wanted them.
    /// </summary>
    private static List<EnteredRate> Join(IReadOnlyList<EnteredRate> typed, IReadOnlyList<EnteredRate> noted)
    {
        var all = typed.Select(t => (Rate: t, IsTyped: true)).Concat(noted.Where(n => typed.All(t => t.From != n.From)).Select(n => (Rate: n, IsTyped: false)));
        var joined = new List<(EnteredRate Rate, bool IsTyped)>();
        foreach (var one in all.OrderBy(a => a.Rate.From))
        {
            if (joined.Count > 0 && joined[^1].Rate.RateBp == one.Rate.RateBp && !(joined[^1].IsTyped && one.IsTyped)) continue;
            joined.Add(one);
        }

        return [.. joined.Select(j => j.Rate)];
    }

    private static NotedStep? NotedOn(IReadOnlyList<NotedStep> noted, DateOnly date) => noted.LastOrDefault(n => n.From <= date);

    /// <summary>The earliest rate also applies to every day before it, as in the forecast and the interest check.</summary>
    private static int? RateOn(IReadOnlyList<EnteredRate> typed, DateOnly date) =>
        typed.Count == 0 ? null : (typed.Any(t => t.From <= date) ? typed.Last(t => t.From <= date) : typed[0]).RateBp;
}
