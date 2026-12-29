using Prospera.Contracts.V1;

namespace Prospera.Server.Loans;

/// <summary>A rate in a loan's terms. Any of them may have been typed, so each counts as if it was.</summary>
internal readonly record struct EnteredRate(DateOnly From, int RateBp);

/// <summary>One date, with what the terms give then and what the bank does.</summary>
/// <param name="CurrentBp">Null when the loan has no rates.</param>
/// <param name="IsUndecided">There is a line for each of the rates that the date may have, of which one at most can be accepted.</param>
internal sealed record ComparedRate(DateOnly From, int? CurrentBp, int NotedBp, NotedEffect Effect, IReadOnlyList<int> Others, bool ByThen, bool IsUndecided);

/// <summary>A loan's rates beside its bank's notes.</summary>
/// <param name="Lines">Each date in order.</param>
/// <param name="Typed">The loan's own, in date order.</param>
internal sealed record RateComparison(IReadOnlyList<ComparedRate> Lines, IReadOnlyList<EnteredRate> Typed)
{
    /// <summary>
    /// The loan's rates with some of the lines accepted. A typed one that differs stays unless its line is among them. Where the loan had the
    /// bank's rate already and a line changes what holds then, such as a typed one that went from before it, the bank's comes in there too.
    /// </summary>
    public IReadOnlyList<EnteredRate> Taking(IEnumerable<ComparedRate> lines)
    {
        var taken = lines.ToList();
        List<EnteredRate> typed = [.. Typed.Where(t => !taken.Exists(l => l.Effect == NotedEffect.Differs && l.From == t.From))], bank = [.. taken.Select(l => new EnteredRate(l.From, l.NotedBp))];
        foreach (var had in Lines.Where(l => l.Effect == NotedEffect.Same))
        {
            if (RateOn(Join(typed, bank), had.From) != had.NotedBp) bank.Add(new(had.From, had.NotedBp));
        }

        return Join(typed, bank);
    }

    /// <param name="knownTo">The date of the loan's latest transaction. Notes say nothing of a rate typed from a later date.</param>
    public static RateComparison Of(IEnumerable<EnteredRate> entered, IReadOnlyList<NotedStep> noted, DateOnly knownTo)
    {
        var typed = entered.OrderBy(e => e.From).ToList();
        var differs = typed.Where(e => Differs(e, noted, knownTo)).ToHashSet();
        var keeping = Join(typed, [.. noted.Where(n => !n.IsUndecided).Select(n => new EnteredRate(n.From, n.RateBp))]);

        var lines = noted.SelectMany(LinesOf).ToList();
        lines.AddRange(typed.Where(t => noted.All(n => n.From != t.From) && (differs.Contains(t) || !keeping.Contains(t)))
            .Select(t => new ComparedRate(t.From, t.RateBp, NotedOn(noted, t.From)!.RateBp, differs.Contains(t) ? NotedEffect.Differs : NotedEffect.Joined, [], false, false)));
        return new([.. lines.OrderBy(l => l.From)], typed);

        IEnumerable<ComparedRate> LinesOf(NotedStep step)
        {
            var now = RateOn(typed, step.From);
            var isTyped = typed.Exists(t => t.From == step.From);
            if (!step.IsUndecided)
            {
                var effect = differs.Any(d => d.From == step.From) ? NotedEffect.Differs : !isTyped && (keeping.Any(k => k.From == step.From) || now != step.RateBp) ? NotedEffect.Added : NotedEffect.Same;
                return [new(step.From, now, step.RateBp, effect, step.Others, step.ByThen, false)];
            }

            // Whoever has one of them has said which.
            int[] rates = [step.RateBp, .. step.Others];
            return rates.Where(r => now is not { } has || !step.Allows(has) || r == has)
                .Select(r => new ComparedRate(step.From, now, r, r == now ? NotedEffect.Same : isTyped ? NotedEffect.Differs : NotedEffect.Added, [.. rates.Where(other => other != r)], step.ByThen, r != now));
        }
    }

    private static bool Differs(EnteredRate typed, IReadOnlyList<NotedStep> noted, DateOnly knownTo)
    {
        if (NotedOn(noted, typed.From) is not { } then || then.Allows(typed.RateBp)) return false;
        if (then.From == typed.From) return true;
        // It is neither of two, and there is no one rate to hold it against.
        if (then.IsUndecided) return false;
        // The bank confirmed this rate later without saying since when, so the typed date may well be the one it began.
        if (noted.FirstOrDefault(n => n.From > typed.From) is { ByThen: true } next && next.Allows(typed.RateBp)) return false;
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
    private static int? RateOn(IReadOnlyList<EnteredRate> rates, DateOnly date) =>
        rates.Count == 0 ? null : (rates.Any(r => r.From <= date) ? rates.Last(r => r.From <= date) : rates[0]).RateBp;
}
