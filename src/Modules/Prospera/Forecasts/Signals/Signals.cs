namespace Prospera.Server.Forecasts.Signals;

/// <summary>Why a payment isn't in what goes on.</summary>
internal enum LeftOutFor
{
    /// <summary>It is far bigger than all the rest of the weeks, and nothing like it is in the records: the rule there was.</summary>
    FarBiggerThanTheRest,

    /// <summary>It is far bigger than the flow usually has, and nothing like it is in the records.</summary>
    UnusualForItsFlow,
}

internal sealed record LeftOut(Payment Payment, LeftOutFor Why);

/// <param name="Cents">What it counts for, with its sign.</param>
internal sealed record Answered(Payment Payment, Data.PaymentSaid Said, long Cents);

/// <summary>What is known of one flow.</summary>
/// <param name="Goes">What counts, over the flow's weeks.</param>
/// <param name="LeftOut">What of the flow's own weeks doesn't count, oldest first.</param>
/// <param name="Answered">What of the flow's own weeks a person answered about, oldest first.</param>
/// <param name="Season">What its months are like. Null is all the same.</param>
internal sealed record FlowSignal(PaymentFlow Flow, GoingOn Goes, IReadOnlyList<LeftOut> LeftOut, IReadOnlyList<Answered>? Answered = null, Season? Season = null)
{
    /// <summary>What it comes to over so many weeks, with the sign of its payments. With a season it is evened out over the year.</summary>
    public long For(int weeks) => Season is null ? Forecasting.Rates.Portion(Goes.Cents, weeks, Flow.Weeks.Count) : Forecasting.Rates.Portion(Season.YearCents(Goes, Flow.Weeks.Count), weeks, 52);

    /// <summary>What it comes to over some days from now on, each with its month's part.</summary>
    public long In(Weeks days) => Season is null ? For(days.Count) : Seasons.Of(Season.Months, For(52), days);

    /// <summary>What it comes to a week, without a sign, rounded as <see cref="Weeks.Average"/> does.</summary>
    public long WeeklyCents => Flow.Weeks.Average(Flow.MoneyOut ? -Goes.Cents : Goes.Cents, Flow.MoneyOut || Flow.IsTransfer);
}

/// <summary>Whether a step is used for the household, and what says so.</summary>
/// <param name="Since">The day it last stopped or began again: when the 13 weeks that said so were over. Null when it is as it was at first.</param>
/// <param name="With">How far off it would have been, over all days stood on.</param>
/// <param name="Without">How far off what was used without it would have been.</param>
internal sealed record StepUse(Step Step, bool IsUsed, DateOnly? Since, Errors With, Errors Without);

/// <param name="Used">The way that is used for all flows.</param>
/// <param name="Steps">Those there was a choice of, in the order they build on each other. None when all is turned off, and then no days were stood on.</param>
/// <param name="Plain">How far off the plain average would have been.</param>
/// <param name="Stands">How many days were stood on. With fewer than <see cref="Hindsight.LeastStands"/> nothing was chosen by them.</param>
/// <param name="Likely">How far off the money at hand is likely to be. Null when all is turned off, or there is nothing to go by.</param>
internal sealed record HouseholdSignals(IReadOnlyList<FlowSignal> Flows, Step Used, IReadOnlyList<StepUse> Steps, Errors Plain, int Stands, Likely? Likely = null);

/// <summary>Tells what goes on in a household's payments from what happened once. The one way in from outside.</summary>
internal static class SignalFinder
{
    /// <param name="records">What the household has paid or been paid besides transfers, of <see cref="RecentPayments.LeastAlikeCents"/> or more: what a payment can be like.</param>
    /// <param name="isOn">Whether the steps are used at all. If not, it is the ordinary rule, and nothing is judged.</param>
    /// <param name="hasSeasons">Whether it is asked which months are dearer than others.</param>
    /// <param name="leastOnce">From what size a payment can be a one-off by the ordinary rule, which the steps build on.</param>
    /// <param name="answers">What people said of payments, by the payment's id. It decides before any of the rules, turned on or off.</param>
    /// <param name="planned">Spending that the forecast takes from envelopes. No average is asked of it: only the likely range goes by it too, as a plan isn't kept to better than its spending ever went by its average.</param>
    /// <param name="readFrom">The first day that payments were read from. Null when it is all there are.</param>
    public static HouseholdSignals Find(IReadOnlyList<PaymentFlow> flows, IReadOnlyCollection<Payment> records, Caution caution = Caution.Usual, bool isOn = true, long leastOnce = RecentPayments.UsualOnceCents,
        IReadOnlyDictionary<Guid, Data.PaymentSaid>? answers = null, DateOnly? readFrom = null, bool hasSeasons = true, IReadOnlyList<PaymentFlow>? planned = null)
    {
        if (answers is { Count: > 0 })
        {
            // What was a one-off is taken away before anything is asked, so it is in no figure and makes nothing else a habit.
            var found = Find([.. flows.Select(f => f with { Payments = Without(f.Payments) })], Without(records),
                answers.Where(a => a.Value == Data.PaymentSaid.Again).Select(a => a.Key).ToHashSet(), caution, isOn, leastOnce, readFrom, hasSeasons, planned is null ? [] : [.. planned.Select(f => f with { Payments = Without(f.Payments) })]);
            return found with { Flows = [.. found.Flows.Zip(flows, (signal, flow) => Answer(signal, flow, records, answers))] };

            IReadOnlyList<Payment> Without(IReadOnlyCollection<Payment> some) => [.. some.Where(p => !answers.TryGetValue(p.Id, out var said) || said != Data.PaymentSaid.OneOff)];
        }

        return Find(flows, records, null, caution, isOn, leastOnce, readFrom, hasSeasons, planned ?? []);
    }

    private static HouseholdSignals Find(IReadOnlyList<PaymentFlow> flows, IReadOnlyCollection<Payment> records, IReadOnlySet<Guid>? again, Caution caution, bool isOn, long leastOnce, DateOnly? readFrom,
        bool hasSeasons, IReadOnlyList<PaymentFlow> planned)
    {
        var rule = Estimators.From(leastOnce);
        var known = new Records(records, leastOnce);
        var now = Now(flows);
        var stands = isOn ? Hindsight.Stands(flows) : [];
        Dictionary<Step, Estimator> ways = Enum.GetValues<Step>().ToDictionary(s => s, s => Estimators.Of(s, caution, rule));
        List<Step> judged = [.. ways.Keys];
        var asked = new Dictionary<object, Dictionary<(Step, DateOnly), Estimate?>>(ReferenceEqualityComparer.Instance);
        var errors = stands.Select(s => Hindsight.On(s, now, [.. judged.Select(Past)])).ToList();
        var past = judged.Select((step, i) => (step, i)).ToDictionary(j => j.step, j => errors.ConvertAll(e => e[j.i]));
        var (used, steps) = isOn ? Choice.Of(stands, past) : (Step.Recent, []);
        return new([.. now.Zip(flows, (k, f) => Signal(k, f, ways[used]) with { Season = SeasonOf(k) })], used, steps, Sum(past[Step.PlainAverage]), stands.Count, isOn ? Likely.Of(now, Now(planned), On) : null);

        // Only a time of year asks which payments made what was said, and it takes two years before the day.
        (Estimate?, Season?) On(Known then, bool isPlanned) => (isPlanned ? null : SeasonOf(then)) is { } season ? (ways[used](then), season) : (Past(used)(then), null);

        Season? SeasonOf(Known its) => hasSeasons ? Seasons.Of(its, readFrom ?? DateOnly.MinValue, caution, isOn, again) : null;

        // What was said on a past day is asked for twice: to choose by, and for the likely range.
        Estimator Past(Step step) => known =>
        {
            if (!asked.TryGetValue(known.Flow, out var its)) asked[known.Flow] = its = [];
            if (its.TryGetValue((step, known.Before), out var had)) return had;
            // Only what it comes to is asked of a past day, and which payments made it would be much to keep.
            return its[(step, known.Before)] = ways[step](known) is { } said ? new(said.Over, new(said.Goes.Cents, [], [], new Dictionary<Guid, long>(), []), []) : null;
        };

        List<Known> Now(IReadOnlyList<PaymentFlow> some)
        {
            var wholes = some.Where(f => f.Group is not null).GroupBy(f => f.Group!).ToDictionary(g => g.Key, g => new Whole(g));
            return [.. some.Select(f => f.Group is null ? Known.Now(f, known) : Known.Now(f, wholes[f.Group], known))];
        }
    }

    /// <summary>Puts back what will happen again where the rules left it out. What they count already stays as it is.</summary>
    private static FlowSignal Answer(FlowSignal signal, PaymentFlow flow, IReadOnlyCollection<Payment> records, IReadOnlyDictionary<Guid, Data.PaymentSaid> answers)
    {
        var (goes, left, answered) = (signal.Goes, signal.LeftOut, new List<Answered>());
        foreach (var one in flow.Payments.Where(p => p.On >= flow.Weeks.From && p.On <= flow.Weeks.To && answers.ContainsKey(p.Id)).OrderBy(p => p.On).ThenBy(p => p.Id))
        {
            var (said, counts) = (answers[one.Id], goes.Counted.GetValueOrDefault(one.Id));
            if (said == Data.PaymentSaid.Again && !goes.Counted.ContainsKey(one.Id))
            {
                IReadOnlyCollection<Payment> alike = [.. (flow.IsTransfer ? flow.Payments : records).Where(p => !answers.TryGetValue(p.Id, out var other) || other != Data.PaymentSaid.OneOff)];
                counts = RecentPayments.Again(one, alike, flow.Weeks, flow.Since, flow.IsTransfer);
                List<long> once = [.. goes.Once];
                once.Remove(Math.Abs(one.Cents));
                goes = goes with { Cents = goes.Cents + counts, Once = once, Counted = new Dictionary<Guid, long>(goes.Counted) { [one.Id] = counts } };
                left = [.. left.Where(l => l.Payment.Id != one.Id)];
            }

            // Nobody has to look further back to know.
            if (said == Data.PaymentSaid.Again) goes = goes with { Unsure = [.. goes.Unsure.Where(p => p.Id != one.Id)] };

            answered.Add(new(one, said, counts));
        }

        return signal with { Flow = flow, Goes = goes, LeftOut = left, Answered = answered };
    }

    internal static Errors Sum(IEnumerable<Errors> some) => some.Aggregate(new Errors(), (sum, e) => sum + e);

    private static FlowSignal Signal(Known known, PaymentFlow flow, Estimator way)
    {
        if (way(known) is not { } estimate) return new(flow, new(0, [], [], new Dictionary<Guid, long>(), []), []);
        var unusual = estimate.Unusual.Select(p => p.Id).ToHashSet();
        List<LeftOut> left = [.. known.In(flow.Weeks).Where(p => !estimate.Goes.Counted.ContainsKey(p.Id))
            .Select(p => new LeftOut(p, unusual.Contains(p.Id) ? LeftOutFor.UnusualForItsFlow : LeftOutFor.FarBiggerThanTheRest))];
        return new(flow, estimate.Goes, left);
    }
}

/// <summary>
/// Which steps a household uses. They are used until they would have been worse by a tenth, and one that stopped begins again only when it would have been better by a tenth, so that one more import
/// doesn't change it back and forth. What was used before isn't stored: it is gone through again from the oldest day.
/// </summary>
internal static class Choice
{
    /// <param name="past">For each way, how far off it would have been on each of the days.</param>
    public static (Step Used, IReadOnlyList<StepUse> Steps) Of(IReadOnlyList<DateOnly> stands, IReadOnlyDictionary<Step, List<Errors>> past)
    {
        var sums = past.ToDictionary(p => p.Key, _ => new Errors());
        // It is used until it is shown to be worse: it is safe on short records, since it asks for half a year by itself.
        var sizes = new State(true);
        for (var i = 0; i < stands.Count; i++)
        {
            foreach (var (step, errors) in past) sums[step] += errors[i];
            if (i + 1 < Hindsight.LeastStands) continue;
            // What is judged on a day was only known 13 weeks later.
            var known = stands[i].AddDays(7 * Hindsight.WeeksJudged);
            sizes = sizes.Next(sums[Step.UsualSizes], sums[Step.Recent], known);
        }

        return (sizes.IsUsed ? Step.UsualSizes : Step.Recent, [new(Step.UsualSizes, sizes.IsUsed, sizes.Since, sums[Step.UsualSizes], sums[Step.Recent])]);
    }

    private readonly record struct State(bool IsUsed, DateOnly? Since = null)
    {
        public State Next(Errors with, Errors without, DateOnly on) => IsUsed
            ? with.OffCents * 10 >= without.OffCents * 11 && with.OffCents > without.OffCents ? new(false, on) : this
            : with.OffCents * 10 <= without.OffCents * 9 && with.OffCents < without.OffCents ? new(true, on) : this;
    }
}
