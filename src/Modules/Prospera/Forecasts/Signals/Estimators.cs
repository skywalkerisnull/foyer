using Prospera.Forecasting;

namespace Prospera.Server.Forecasts.Signals;

/// <summary>The ways to say what goes on, each with what the one before it does.</summary>
internal enum Step
{
    /// <summary>All of the weeks divided by how many they are.</summary>
    PlainAverage,

    /// <summary><see cref="RecentPayments"/>.</summary>
    Recent,

    /// <summary>And what is unusual for its flow left out.</summary>
    UsualSizes,
}

/// <summary>What a flow comes to when it goes on.</summary>
/// <param name="Over">The weeks that <see cref="Goes"/> is of.</param>
/// <param name="Unusual">Those that are left out for being unusual. They are in <see cref="GoingOn.Once"/> too.</param>
internal sealed record Estimate(Weeks Over, GoingOn Goes, IReadOnlyList<Payment> Unusual)
{
    /// <summary>What it says of so many weeks, with the sign of the payments.</summary>
    public long For(int weeks) => Rates.Portion(Goes.Cents, weeks, Over.Count);
}

/// <summary>Says what goes on from what is known. Null when there isn't a full week.</summary>
internal delegate Estimate? Estimator(Known known);

internal static class Estimators
{
    /// <summary>What there is without any of this, on what is settled for it.</summary>
    public static readonly OrdinaryRule AsItIs = From(RecentPayments.UsualOnceCents);

    /// <summary>The same, with the size from which one can be a one-off.</summary>
    public static OrdinaryRule From(long leastOnce) => (flow, payments, alike, weeks) =>
        flow.IsTransfer ? RecentPayments.Moved(alike, weeks, flow.Since, leastOnce) : RecentPayments.Of(payments, alike, weeks, flow.MoneyOut, flow.Since, leastOnce);

    public static Estimator Of(Step step, Caution caution, OrdinaryRule ordinary) => known => known.Usual is not { } weeks ? null
        : step == Step.PlainAverage ? new(weeks, Plain(known.In(weeks)), [])
        : Counted(known, weeks, step >= Step.UsualSizes ? UsualSizes.Unusual(known, weeks, caution) : [], ordinary);

    private static GoingOn Plain(ArraySegment<Payment> payments) => new(payments.Sum(p => p.Cents), [], [], payments.ToDictionary(p => p.Id, p => p.Cents), []);

    private static Estimate Counted(Known known, Weeks weeks, IReadOnlyList<Payment> unusual, OrdinaryRule ordinary)
    {
        var without = unusual.Select(p => p.Id).ToHashSet();
        IReadOnlyCollection<Payment> payments = without.Count == 0 ? known.In(weeks) : [.. known.In(weeks).Where(p => !without.Contains(p.Id))];
        var goes = Own(known, without.Count == 0 ? known.Ordinarily(weeks, Rule) : Rule(), payments);
        return new(weeks, unusual.Count == 0 ? goes : goes with { Once = [.. goes.Once, .. unusual.Select(p => Math.Abs(p.Cents))] }, unusual);

        GoingOn Rule()
        {
            if (known.Flow.IsTransfer) return ordinary(known.Flow, payments, without.Count == 0 ? known.Ever : [.. known.Ever.Where(p => !without.Contains(p.Id))], weeks);
            // Only this flow's part of a split payment is left out.
            var parts = unusual.ToLookup(p => p.Id, p => p.Cents);
            IReadOnlyCollection<Payment> all = without.Count == 0 ? known.Group(weeks) : [.. known.Group(weeks).Select(p => p with { Cents = p.Cents - parts[p.Id].Sum() }).Where(p => p.Cents != 0)];
            return ordinary(known.Flow, all, known.Near(all, weeks), weeks);
        }
    }

    /// <summary>This flow's part of what the rule said of its group.</summary>
    private static GoingOn Own(Known known, GoingOn goes, IReadOnlyCollection<Payment> own)
    {
        // The usual case for one that is alone.
        if (known.Flow.Group is null) return goes;
        var (cents, once, unsure, seldom, counted) = (0L, new List<long>(), new List<Payment>(), new List<long>(), new Dictionary<Guid, long>());
        foreach (var part in own)
        {
            var (size, all) = (Math.Abs(part.Cents), known.WholeOf(part));
            // Two parts that cancel out are nothing together, and each still counts for its category.
            var whole = all == 0 ? part.Cents : goes.Counted.TryGetValue(part.Id, out var said) ? said : (long?)null;
            if (whole is not { } counts)
            {
                once.Add(size);
                continue;
            }

            var its = all is 0 || all == part.Cents ? counts : Rates.Portion(Math.Sign(all) * counts, part.Cents, Math.Abs(all));
            if (Math.Abs(counts) < Math.Abs(all) && goes.Seldom.Contains(Math.Abs(all))) seldom.Add(size);
            if (goes.Unsure.Any(p => p.Id == part.Id)) unsure.Add(part);
            cents += counted[part.Id] = its;
        }

        return new(cents, once, unsure, counted, seldom);
    }
}
