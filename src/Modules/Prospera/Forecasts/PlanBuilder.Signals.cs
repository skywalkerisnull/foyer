using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using LeftOutFor = Prospera.Server.Forecasts.Signals.LeftOutFor;
using Step = Prospera.Server.Forecasts.Signals.Step;

namespace Prospera.Server.Forecasts;

/// <summary>A payment that isn't repeated.</summary>
/// <param name="Cents">Without a sign.</param>
/// <param name="Category">Its category's name, or empty.</param>
/// <param name="Id">The transaction, of two the one that the money left.</param>
internal sealed record LargeOnce(DateOnly On, long Cents, LeftOutFor Why, string Category, Guid Id);

/// <summary>A payment of the recent weeks that a person answered about.</summary>
/// <param name="Id">The transaction that has the answer.</param>
/// <param name="Cents">Without a sign.</param>
/// <param name="Category">Its category's name; empty when it has none or several.</param>
/// <param name="From">For a transfer, the account it left, and <paramref name="To"/> the one it reached.</param>
/// <param name="WeeklyCents">What it counts for a week, without a sign.</param>
internal sealed record AnsweredPayment(Guid Id, DateOnly On, long Cents, bool IsMoneyIn, string Category, Guid? From, Guid? To, PaymentSaid Said, uint Version, long WeeklyCents);

/// <param name="WeeklyOffCents">How far off it would have been, a week, over all the household's averages together.</param>
/// <param name="Since">When it last stopped or began again. Null is all along.</param>
internal sealed record JudgedStep(Step Step, bool IsUsed, DateOnly? Since, long WeeklyOffCents);

/// <summary>How well the averages would have done on past days, each way there is.</summary>
/// <param name="Days">How many days were stood on.</param>
internal sealed record Judged(IReadOnlyList<JudgedStep> Steps, int Days)
{
    public static Judged? Of(Signals.HouseholdSignals found)
    {
        if (found.Stands < Signals.Hindsight.LeastStands || found.Steps is not [var sizes]) return null;
        return new([new(Step.PlainAverage, false, null, Weekly(found.Plain)), new(Step.Recent, true, null, Weekly(sizes.Without)),
            new(sizes.Step, sizes.IsUsed, sizes.Since, Weekly(sizes.With))], found.Stands);

        long Weekly(Signals.Errors errors) => (long)(errors.OffCents / (found.Stands * Signals.Hindsight.WeeksJudged));
    }
}

public sealed partial class PlanBuilder
{
    /// <summary>What moved between two accounts. The flows, one from each, are only there when they are averaged.</summary>
    private sealed record PairMoves(Guid One, Guid Two, IReadOnlyList<(DateOnly Date, long Cents, Guid From, Guid To, Guid? Id)> Moves, Signals.PaymentFlow? Forward, Signals.PaymentFlow? Backward);

    /// <summary>What a budget earns or spends, or what moves one way between two accounts, by its flows.</summary>
    private sealed record Average(IReadOnlyList<Signals.FlowSignal> Flows)
    {
        public IReadOnlyList<long> Once { get; } = [.. Flows.SelectMany(f => f.Goes.Once)];
        public IReadOnlyList<long> Unsure { get; } = [.. Flows.SelectMany(f => f.Goes.Unsure)];
        public IReadOnlyList<long> Seldom { get; } = [.. Flows.SelectMany(f => f.Goes.Seldom)];

        /// <summary>Whether large transfers in it go by the year.</summary>
        public bool IsByYear => Flows.Any(f => f.Goes.IsByYear);

        /// <summary>The one-offs, oldest first.</summary>
        public IReadOnlyList<LargeOnce> LeftOut { get; } = [.. Flows.SelectMany(f => f.LeftOut.Select(l => new LargeOnce(l.Payment.On, Math.Abs(l.Payment.Cents), l.Why, f.Flow.Name, l.Payment.Id))).OrderBy(o => o.On)];

        /// <summary>What it all comes to over some weeks.</summary>
        public long For(Weeks weeks) => Flows.Sum(f => f.For(weeks.Count));

        /// <summary>What a payment is in it for, all its parts together.</summary>
        public long Counted(Guid payment) => Flows.Sum(f => f.Goes.Counted.GetValueOrDefault(payment));
    }

    /// <summary>
    /// What moved from one of a pair's accounts, with what each paid back taken off. One that reached two accounts of a budget is one payment, on the first day that either bank shows it.
    /// </summary>
    internal static IReadOnlyList<Payment> OneWay(Guid from, IEnumerable<(DateOnly Date, long Cents, Guid From, Guid To, Guid? Id)> moved) => [.. moved.Where(m => m.From == from)
        .GroupBy(m => m.Id ?? Guid.NewGuid()).Select(g => (Date: g.Min(m => m.Date), Cents: g.Sum(m => m.Cents), g.First().Id)).GroupBy(m => m.Date).SelectMany(day =>
    {
        // It comes off that one, or it would be left when the transfer is left out.
        var (sums, less) = (day.Where(m => m.Cents > 0).Select(m => (m.Cents, m.Id)).OrderByDescending(m => m.Cents).ToList(), -day.Where(m => m.Cents < 0).Sum(m => m.Cents));
        for (var i = 0; i < sums.Count && less > 0; i++)
        {
            var off = Math.Min(less, sums[i].Cents);
            (sums[i], less) = ((sums[i].Cents - off, sums[i].Id), less - off);
        }

        return sums.Where(s => s.Cents > 0).Concat(less > 0 ? [(Cents: -less, Id: null)] : []).Select(s => new Payment(s.Id ?? Guid.NewGuid(), from, day.Key, s.Cents, ""));
    })];

    /// <summary>All of its weeks as they were, with nothing left out.</summary>
    internal static Signals.FlowSignal Whole(Signals.PaymentFlow of)
    {
        var recently = of.Payments.Where(m => m.On >= of.Weeks.From && m.On <= of.Weeks.To).ToList();
        return new(of, new(recently.Sum(m => m.Cents), [], [], recently.ToDictionary(m => m.Id, m => m.Cents), []), []);
    }

    /// <summary>What was answered, oldest first. The parts of a split payment are one, and so is one that several budgets have a part of.</summary>
    /// <param name="signals">Each flow, and for a transfer the two accounts it is between.</param>
    /// <param name="answeredBy">The answer for each payment. It can be on another of the transactions that are one transfer, and then that one is told, or taking it back would do nothing.</param>
    internal static IReadOnlyList<AnsweredPayment> AnsweredIn(IEnumerable<(Signals.FlowSignal Signal, (Guid One, Guid Two)? Pair)> signals, IReadOnlyDictionary<Guid, PaymentAnswerEntity> answeredBy) =>
        [.. signals.SelectMany(s => (s.Signal.Answered ?? []).Select(p => (p, s.Signal.Flow, s.Pair))).GroupBy(a => answeredBy[a.p.Payment.Id].TransactionId).Select(g =>
        {
            var (one, _, pair) = g.OrderBy(a => a.p.Payment.On).First();
            var (names, cents, its) = (g.Select(a => a.Flow.Name).Distinct().ToList(), g.Sum(a => a.p.Payment.Cents), answeredBy[one.Payment.Id]);
            Guid? to = pair is not { } ends ? null : ends.One == one.Payment.Account ? ends.Two : ends.One;
            return new AnsweredPayment(g.Key, one.Payment.On, Math.Abs(cents), pair is null && cents > 0, names is [var name] ? name : "", pair is null ? null : one.Payment.Account, to, one.Said, its.Version,
                g.Sum(a => a.Flow.Weeks.Average(Math.Abs(a.p.Cents), moneyOut: true)));
        }).OrderBy(a => a.On).ThenBy(a => a.Id)];

    internal static Signals.Caution CautionOf(HomeChoices home) => Enum.Parse<Signals.Caution>(home.Get(ProsperaSettings.UnusualCaution));

    /// <summary>
    /// The payments from before the recent weeks that recurring items stand for, whenever the items begin. As <see cref="RecurringAsync"/> has it for those in the weeks, an item
    /// stands for one a day: another alike on that day is other money then too.
    /// </summary>
    internal static HashSet<Guid> LikeItems(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<Candidate> older, PaymentMatch match)
    {
        var (taken, had, byAccount) = (new HashSet<Guid>(), new HashSet<(Guid Item, DateOnly On)>(), items.OrderBy(i => i.Id).ToLookup(i => i.AccountId));
        foreach (var row in older.OrderBy(r => r.Date).ThenBy(r => r.Id))
        {
            foreach (var item in byAccount[row.AccountId])
            {
                if (!row.MatchText.Contains(item.MatchText, StringComparison.Ordinal) || had.Contains((item.Id, row.Date)) || !Like(item, row, match)) continue;
                had.Add((item.Id, row.Date));
                taken.Add(row.Id);
                break;
            }
        }

        return taken;
    }

    /// <summary>
    /// What an assistant is told of the gaps: nothing about tax, and of the others the kind, the name and the average, never the sentence or what was left out (ADR-0004). The sentences have
    /// single payments in them, with why they count or don't.
    /// </summary>
    internal static IReadOnlyList<Gap> ForAssistant(IEnumerable<Gap> gaps) => [.. gaps.Where(g => !AboutTax.Contains(g.Kind)).Select(g => g with { Message = "", OneOffs = [] })];
}
