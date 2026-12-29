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

/// <summary>What is known of one flow.</summary>
/// <param name="Goes">What counts, over the flow's weeks.</param>
/// <param name="LeftOut">What of the flow's own weeks doesn't count, oldest first.</param>
internal sealed record FlowSignal(PaymentFlow Flow, GoingOn Goes, IReadOnlyList<LeftOut> LeftOut)
{
    /// <summary>What it comes to over so many weeks, with the sign of its payments.</summary>
    public long For(int weeks) => Forecasting.Rates.Portion(Goes.Cents, weeks, Flow.Weeks.Count);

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
internal sealed record HouseholdSignals(IReadOnlyList<FlowSignal> Flows, Step Used, IReadOnlyList<StepUse> Steps, Errors Plain, int Stands);

/// <summary>Tells what goes on in a household's payments from what happened once. The one way in from outside.</summary>
internal static class SignalFinder
{
    /// <param name="records">What the household has paid or been paid besides transfers, of <see cref="RecentPayments.LeastAlikeCents"/> or more: what a payment can be like.</param>
    /// <param name="isOn">Whether the steps are used at all. If not, it is the ordinary rule, and nothing is judged.</param>
    /// <param name="ordinary">The rule that the steps build on. Null is <see cref="Estimators.AsItIs"/>.</param>
    public static HouseholdSignals Find(IReadOnlyList<PaymentFlow> flows, IReadOnlyCollection<Payment> records, Caution caution = Caution.Usual, bool isOn = true, OrdinaryRule? ordinary = null)
    {
        var rule = ordinary ?? Estimators.AsItIs;
        var known = new Records(records);
        var wholes = flows.Where(f => f.Group is not null).GroupBy(f => f.Group!).ToDictionary(g => g.Key, g => new Whole(g));
        var now = flows.Select(f => f.Group is null ? Known.Now(f, known) : Known.Now(f, wholes[f.Group], known)).ToList();
        var stands = isOn ? Hindsight.Stands(flows) : [];
        Dictionary<Step, Estimator> ways = Enum.GetValues<Step>().ToDictionary(s => s, s => Estimators.Of(s, caution, rule));
        List<Step> judged = [.. ways.Keys];
        var errors = stands.Select(s => Hindsight.On(s, now, [.. judged.Select(j => ways[j])])).ToList();
        var past = judged.Select((step, i) => (step, i)).ToDictionary(j => j.step, j => errors.ConvertAll(e => e[j.i]));
        var (used, steps) = isOn ? Choice.Of(stands, past) : (Step.Recent, []);
        return new([.. now.Zip(flows, (k, f) => Signal(k, f, ways[used]))], used, steps, Sum(past[Step.PlainAverage]), stands.Count);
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
