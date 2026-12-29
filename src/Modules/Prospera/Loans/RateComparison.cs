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
/// <param name="Unsure">The dates for which the bank's notes give more than one rate. An entry from one of them says which it was, so it stays even where it changes nothing.</param>
internal sealed record RateComparison(IReadOnlyList<ComparedRate> Lines, IReadOnlyList<EnteredRate> Typed, IReadOnlySet<DateOnly> Unsure)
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
            if (RateOn(Join(typed, bank, Unsure), had.From) != had.NotedBp) bank.Add(new(had.From, had.NotedBp));
        }

        return Join(typed, bank, Unsure);
    }

    /// <param name="knownTo">The date of the loan's latest transaction. Notes say nothing of a rate typed from a later date.</param>
    public static RateComparison Of(IEnumerable<EnteredRate> entered, IReadOnlyList<NotedStep> noted, DateOnly knownTo)
    {
        var typed = entered.OrderBy(e => e.From).ToList();
        var unsure = noted.Where(n => n.IsUndecided).Select(n => n.From).ToHashSet();
        // Whoever entered one of a day's rates from that very day has said which. One from before it only goes on, and says nothing of the day.
        List<NotedStep> steps = [.. noted.Select(n => n.IsUndecided && typed.FirstOrDefault(t => t.From == n.From) is { RateBp: > 0 } said && n.Allows(said.RateBp)
            ? n with { RateBp = said.RateBp, Others = [.. n.Rates.Where(r => r != said.RateBp)], IsUndecided = false } : n)];
        var differs = typed.Where(e => Differs(e, steps, knownTo)).ToHashSet();
        var keeping = Join(typed, [.. steps.Where(n => !n.IsUndecided).Select(n => new EnteredRate(n.From, n.RateBp))], unsure);

        var lines = steps.SelectMany(LinesOf).ToList();
        var between = typed.Where(t => steps.TrueForAll(n => n.From != t.From)).ToList();
        lines.AddRange(between.Where(t => !keeping.Contains(t)).Select(t => new ComparedRate(t.From, t.RateBp, t.RateBp, NotedEffect.Joined, [], false, false)));
        // After a day that may have either of two, each of them that this isn't.
        lines.AddRange(between.Where(differs.Contains).SelectMany(t => NotedOn(steps, t.From)!.Rates.Where(r => r != t.RateBp).Select(r => new ComparedRate(t.From, t.RateBp, r, NotedEffect.Differs, [], false, false))));
        return new([.. lines.OrderBy(l => l.From)], typed, unsure);

        IEnumerable<ComparedRate> LinesOf(NotedStep step)
        {
            var now = RateOn(typed, step.From);
            var isTyped = typed.Exists(t => t.From == step.From);
            if (!step.IsUndecided)
            {
                var effect = differs.Any(d => d.From == step.From) ? NotedEffect.Differs : !isTyped && (keeping.Any(k => k.From == step.From) || now != step.RateBp) ? NotedEffect.Added : NotedEffect.Same;
                return [new(step.From, now, step.RateBp, effect, step.Others, step.ByThen, false)];
            }

            return step.Rates.Select(r => new ComparedRate(step.From, now, r, isTyped ? NotedEffect.Differs : NotedEffect.Added, [.. step.Rates.Where(other => other != r)], step.ByThen, true));
        }
    }

    private static bool Differs(EnteredRate typed, IReadOnlyList<NotedStep> noted, DateOnly knownTo)
    {
        if (NotedOn(noted, typed.From) is not { } then || (!then.IsUndecided && then.RateBp == typed.RateBp)) return false;
        if (then.From == typed.From) return true;
        // The bank confirmed this rate later without saying since when, so the typed date may well be the one it began.
        if (noted.FirstOrDefault(n => n.From > typed.From) is { ByThen: true } next && next.Allows(typed.RateBp)) return false;
        return typed.From <= knownTo;
    }

    /// <summary>
    /// Both in date order, a typed one before a noted one of the same date. Of two in a row with the same rate the later goes, unless both
    /// were typed: those are as somebody wanted them. So is one from a date that the bank's notes are unsure of.
    /// </summary>
    private static List<EnteredRate> Join(IReadOnlyList<EnteredRate> typed, IReadOnlyList<EnteredRate> noted, IReadOnlySet<DateOnly> unsure)
    {
        var all = typed.Select(t => (Rate: t, IsTyped: true)).Concat(noted.Where(n => typed.All(t => t.From != n.From)).Select(n => (Rate: n, IsTyped: unsure.Contains(n.From))));
        var joined = new List<(EnteredRate Rate, bool IsTyped)>();
        foreach (var one in all.OrderBy(a => a.Rate.From))
        {
            if (joined.Count > 0 && joined[^1].Rate.RateBp == one.Rate.RateBp && !unsure.Contains(one.Rate.From) && !(joined[^1].IsTyped && one.IsTyped)) continue;
            joined.Add(one);
        }

        return [.. joined.Select(j => j.Rate)];
    }

    private static NotedStep? NotedOn(IReadOnlyList<NotedStep> noted, DateOnly date) => noted.LastOrDefault(n => n.From <= date);

    /// <summary>The earliest rate also applies to every day before it, as in the forecast and the interest check.</summary>
    private static int? RateOn(IReadOnlyList<EnteredRate> rates, DateOnly date) =>
        rates.Count == 0 ? null : (rates.Any(r => r.From <= date) ? rates.Last(r => r.From <= date) : rates[0]).RateBp;
}
