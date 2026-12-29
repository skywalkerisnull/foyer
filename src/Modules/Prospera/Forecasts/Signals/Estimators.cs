using Prospera.Forecasting;

namespace Prospera.Server.Forecasts.Signals;

/// <summary>The ways to say what goes on, each with what the one before it does.</summary>
internal enum Step
{
    /// <summary>All of the weeks divided by how many they are.</summary>
    PlainAverage,

    /// <summary><see cref="RecentPayments"/>.</summary>
    Recent,

    /// <summary>And what is unusual for its flow left out, and what is missing by now not made up for.</summary>
    UsualSizes,

    /// <summary>And only the weeks since the level changed.</summary>
    Levels,
}

/// <summary>What a flow comes to when it goes on.</summary>
/// <param name="Over">The weeks that <see cref="Goes"/> is of. They are fewer than were asked for when the level changed in them, so an amount a week is always over these.</param>
/// <param name="Unusual">Those that are left out for being unusual. They are in <see cref="GoingOn.Once"/> too.</param>
/// <param name="ChangedOn">The Monday that the weeks begin on because the level changed. Null when it didn't, or longer ago than the weeks go back.</param>
internal sealed record Estimate(Weeks Over, GoingOn Goes, IReadOnlyList<Payment> Unusual, DateOnly? ChangedOn)
{
    /// <summary>What it says of so many weeks, with the sign of the payments.</summary>
    public long For(int weeks) => Rates.Portion(Goes.Cents, weeks, Over.Count);
}

/// <summary>Says what goes on from what is known. Null when there isn't a full week.</summary>
internal delegate Estimate? Estimator(Known known);

internal static class Estimators
{
    /// <summary>How late a regular payment may be before it is missing.</summary>
    private const int DaysLate = 1;

    /// <summary>What there is without any of this, on what is settled for it.</summary>
    public static GoingOn AsItIs(PaymentFlow flow, IReadOnlyCollection<Payment> payments, IReadOnlyCollection<Payment> alike, Weeks weeks) =>
        flow.IsTransfer ? RecentPayments.Moved(alike, weeks, flow.Since) : RecentPayments.Of(payments, alike, weeks, flow.MoneyOut, flow.Since);

    public static Estimator Of(Step step, Caution caution, OrdinaryRule ordinary, LevelRule? levels = null) => known =>
    {
        if (known.Usual is not { } weeks) return null;
        if (step == Step.PlainAverage) return new(weeks, Plain(known.In(weeks)), [], null);
        var changed = step == Step.Levels ? Levels.Changed(known, levels ?? LevelRule.Settled) : null;
        // One from before the weeks changes nothing: they are all at the new level.
        if (changed > weeks.From) weeks = weeks with { From = changed.Value };
        else if (step == Step.Levels) return known.WithUsualSizes(caution, () => Usual(null));
        return step == Step.UsualSizes ? known.WithUsualSizes(caution, () => Usual(null)) : Usual(changed);

        Estimate Usual(DateOnly? changed)
        {
            var unusual = step >= Step.UsualSizes ? UsualSizes.Unusual(known, weeks, caution) : [];
            return Counted(known, weeks, unusual, ordinary, step >= Step.UsualSizes) with { ChangedOn = changed };
        }
    };

    private static GoingOn Plain(ArraySegment<Payment> payments) => new(payments.Sum(p => p.Cents), [], [], payments.ToDictionary(p => p.Id, p => p.Cents), []);

    private static Estimate Counted(Known known, Weeks weeks, IReadOnlyList<Payment> unusual, OrdinaryRule ordinary, bool isAdjusted)
    {
        var without = unusual.Select(p => p.Id).ToHashSet();
        IReadOnlyCollection<Payment> payments = without.Count == 0 ? known.In(weeks) : [.. known.In(weeks).Where(p => !without.Contains(p.Id))];
        var goes = Own(known, without.Count == 0 ? known.Ordinarily(weeks, Rule) : Rule(), payments);
        if (isAdjusted) goes = WithoutWhatIsMissing(goes, payments, weeks);
        return new(weeks, unusual.Count == 0 ? goes : goes with { Once = [.. goes.Once, .. unusual.Select(p => Math.Abs(p.Cents))] }, unusual, null);

        GoingOn Rule()
        {
            if (known.Flow.IsTransfer) return ordinary(known.Flow, payments, without.Count == 0 ? known.Ever : [.. known.Ever.Where(p => !without.Contains(p.Id))], weeks);
            // Only this flow's part of a split payment is left out.
            var parts = unusual.ToLookup(p => p.Id, p => p.Cents);
            IReadOnlyCollection<Payment> all = without.Count == 0 ? known.Group(weeks) : [.. known.Group(weeks).Select(p => p with { Cents = p.Cents - parts[p.Id].Sum() }).Where(p => p.Cents != 0)];
            return ordinary(known.Flow, all, known.Near(all), weeks);
        }
    }

    /// <summary>This flow's part of what the rule said of its group.</summary>
    private static GoingOn Own(Known known, GoingOn goes, IReadOnlyCollection<Payment> own)
    {
        // The usual case for one that is alone.
        if (known.Flow.Group is null) return goes;
        var (cents, once, unsure, seldom, counted) = (0L, new List<long>(), new List<long>(), new List<long>(), new Dictionary<Guid, long>());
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
            if (goes.Unsure.Contains(Math.Abs(all))) unsure.Add(size);
            cents += counted[part.Id] = its;
        }

        return new(cents, once, unsure, counted, seldom);
    }

    /// <summary>
    /// Twelve weekly rents in 13 weeks count as 13 by the ordinary rule, since the weeks may only be cut at an odd day. If the next was due by now and
    /// didn't come, another may have taken its place, and then the old would be added to the new. So these count for no more than there were.
    /// </summary>
    private static GoingOn WithoutWhatIsMissing(GoingOn goes, IReadOnlyCollection<Payment> payments, Weeks weeks)
    {
        var more = payments.Where(p => goes.Counted.TryGetValue(p.Id, out var counted) && Math.Abs(counted) > Math.Abs(p.Cents)).ToList();
        if (more.Count == 0) return goes;
        var counted = new Dictionary<Guid, long>(goes.Counted);
        var cents = goes.Cents;
        foreach (var series in more.GroupBy(p => (Math.Sign(p.Cents), RecentPayments.Words(p.Text))))
        {
            var days = series.Select(p => p.On.DayNumber).Distinct().Order().ToList();
            var (last, times) = (days[^1], days.Count - 1);
            if (times == 0 || (weeks.To.DayNumber - last - DaysLate) * times < last - days[0]) continue;
            foreach (var one in series)
            {
                cents += one.Cents - counted[one.Id];
                counted[one.Id] = one.Cents;
            }
        }

        return goes with { Cents = cents, Counted = counted };
    }
}
