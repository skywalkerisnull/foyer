using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using LeftOutFor = Prospera.Server.Forecasts.Signals.LeftOutFor;
using Step = Prospera.Server.Forecasts.Signals.Step;

namespace Prospera.Server.Forecasts;

/// <summary>A payment far bigger than the rest that is told by itself: one that isn't repeated, or one that is as nobody can say yet.</summary>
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
/// <param name="IsOtherAnswered">Whether another side of it has an answer of its own, which holds once this one is taken back.</param>
internal sealed record AnsweredPayment(Guid Id, DateOnly On, long Cents, bool IsMoneyIn, string Category, Guid? From, Guid? To, PaymentSaid Said, uint Version, long WeeklyCents, bool IsOtherAnswered = false);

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
    private sealed record PairMoves(Guid One, Guid Two, IReadOnlyList<(DateOnly Date, long Cents, Guid From, Guid To, Guid Id)> Moves, Signals.PaymentFlow? Forward, Signals.PaymentFlow? Backward);

    /// <summary>How many categories the details name with what their dearest month was before.</summary>
    private const int MostDearTold = 3, MostByYearTold = 3;

    /// <summary>What a budget earns or spends, or what moves one way between two accounts, by its flows.</summary>
    private sealed record Average(IReadOnlyList<Signals.FlowSignal> Flows)
    {
        public IReadOnlyList<long> Once { get; } = [.. Flows.SelectMany(f => f.Goes.Once)];
        public IReadOnlyList<long> Seldom { get; } = [.. Flows.SelectMany(f => f.Goes.Seldom)];

        /// <summary>Whether large transfers in it go by the year.</summary>
        public bool IsByYear => Flows.Any(f => f.Goes.IsByYear);

        /// <summary>The one-offs, oldest first.</summary>
        public IReadOnlyList<LargeOnce> LeftOut { get; } = [.. Flows.SelectMany(f => f.LeftOut.Select(l => new LargeOnce(l.Payment.On, Math.Abs(l.Payment.Cents), l.Why, f.Flow.Name, l.Payment.Id))).OrderBy(o => o.On)];

        /// <summary>Those the records are too short to tell of, which are in it, oldest first.</summary>
        public IReadOnlyList<LargeOnce> Unsure { get; } = [.. Flows.SelectMany(f => f.Goes.Unsure.Select(p => new LargeOnce(p.On, Math.Abs(p.Cents), LeftOutFor.FarBiggerThanTheRest, f.Flow.Name, p.Id))).OrderBy(o => o.On)];

        /// <summary>What it all comes to over some weeks.</summary>
        public long For(Weeks weeks) => Flows.Sum(f => f.For(weeks.Count));

        /// <summary>What a day of each month has, in ten-thousandths of a day of the year, all its flows together. Null when all months are the same.</summary>
        public IReadOnlyList<int>? Months
        {
            get
            {
                var all = Flows.Aggregate((Int128)0, (sum, f) => sum + f.For(52));
                if (all == 0 || Flows.All(f => f.Season is null)) return null;
                // A kind of spending that is more refunds than payments can turn the sign of a month, and no month pays anyone back.
                return [.. Enumerable.Range(0, 12).Select(m => (int)Int128.Clamp(Flows.Aggregate((Int128)0, (sum, f) => sum + ((Int128)f.For(52) * (f.Season?.Months[m] ?? 10_000))) / all, 0, 120_000))];
            }
        }

        /// <summary>How many full years say so: the fewest of any flow's.</summary>
        public int Years => Flows.Where(f => f.Season is not null).Select(f => f.Season!.Years).DefaultIfEmpty(0).Min();

        /// <summary>The categories that have dear months, the one that is the most dearer in its dearest first.</summary>
        public IReadOnlyList<(string Category, Signals.Season Season)> Dear => [.. Flows.Where(f => f.Season is { Past.Count: > 0 }).Select(f => (f.Flow.Name, Season: f.Season!))
            .OrderByDescending(f => f.Season.Past[^1].Cents - f.Season.UsualCents).ThenBy(f => f.Name, StringComparer.Ordinal)];

        /// <summary>What a payment is in it for, all its parts together.</summary>
        public long Counted(Guid payment) => Flows.Sum(f => f.Goes.Counted.GetValueOrDefault(payment));
    }

    /// <summary>What was marked as moved up to a day, with the transaction each goes by and the first day that any bank shows of it. One that reached several accounts is there whole or not at all.</summary>
    internal static IReadOnlyList<(Budgets.MarkedMove Move, Guid Id, DateOnly On)> Until(IEnumerable<Budgets.MarkedMove> marked, DateOnly last) =>
        [.. marked.GroupBy(m => m.Left?.Id ?? m.Arrived[0].Side.Id).Select(g => (g.Key, On: g.Min(m => m.On), Moves: g)).Where(g => g.On <= last).SelectMany(g => g.Moves.Select(m => (m, g.Key, g.On)))];

    /// <summary>
    /// What moved from one of a pair's accounts. One that reached two accounts of a budget is one payment, on the first day that either bank shows it, and what it paid back comes off it
    /// and no other. What paid back without its transfer is less moved.
    /// </summary>
    internal static IReadOnlyList<Payment> OneWay(Guid from, IEnumerable<(DateOnly Date, long Cents, Guid From, Guid To, Guid Id)> moved) =>
        [.. moved.Where(m => m.From == from).GroupBy(m => m.Id).Select(g => new Payment(g.Key, from, g.Min(m => m.Date), g.Sum(m => m.Cents), "")).Where(p => p.Cents != 0)];

    /// <summary>All of its weeks as they were, with nothing left out.</summary>
    internal static Signals.FlowSignal Whole(Signals.PaymentFlow of)
    {
        var recently = of.Payments.Where(m => m.On >= of.Weeks.From && m.On <= of.Weeks.To).ToList();
        return new(of, new(recently.Sum(m => m.Cents), [], [], recently.ToDictionary(m => m.Id, m => m.Cents), []), []);
    }

    /// <summary>What was answered, oldest first. The parts of a split payment are one, and so is one that several budgets have a part of.</summary>
    /// <param name="signals">Each flow, and for a transfer the two accounts it is between.</param>
    /// <param name="answeredBy">The answer for each payment. It can be on another of the transactions that are one transfer, and then that one is told, or taking it back would do nothing.</param>
    /// <param name="answeredTwice">The payments that several of their transactions have an answer for, each its own.</param>
    internal static IReadOnlyList<AnsweredPayment> AnsweredIn(IEnumerable<(Signals.FlowSignal Signal, (Guid One, Guid Two)? Pair)> signals, IReadOnlyDictionary<Guid, PaymentAnswerEntity> answeredBy, IReadOnlySet<Guid>? answeredTwice = null) =>
        [.. signals.SelectMany(s => (s.Signal.Answered ?? []).Select(p => (p, s.Signal.Flow, s.Pair, IsByYear: s.Signal.Season?.IsByLastYear(s.Signal.Goes, s.Signal.Flow.Weeks.Count) == true))).GroupBy(a => answeredBy[a.p.Payment.Id].TransactionId).Select(g =>
        {
            var (one, _, pair, _) = g.OrderBy(a => a.p.Payment.On).First();
            var (names, cents, its) = (g.Select(a => a.Flow.Name).Distinct().ToList(), g.Sum(a => a.p.Payment.Cents), answeredBy[one.Payment.Id]);
            Guid? to = pair is not { } ends ? null : ends.One == one.Payment.Account ? ends.Two : ends.One;
            return new AnsweredPayment(g.Key, one.Payment.On, Math.Abs(cents), pair is null && cents > 0, names is [var name] ? name : "", pair is null ? null : one.Payment.Account, to, one.Said, its.Version,
                // Where the last twelve months say what a year comes to, it is in it once, whatever it counts for in these weeks.
                g.Sum(a => a.IsByYear ? a.p.Cents == 0 ? 0 : (Math.Abs(a.p.Payment.Cents) + 51) / 52 : a.Flow.Weeks.Average(Math.Abs(a.p.Cents), moneyOut: true)), g.Any(a => answeredTwice?.Contains(a.p.Payment.Id) == true));
        }).OrderBy(a => a.On).ThenBy(a => a.Id)];

    internal static Signals.Caution CautionOf(HomeChoices home) => Enum.Parse<Signals.Caution>(home.Get(ProsperaSettings.UnusualCaution));

    internal static long LeastOnceOf(HomeChoices home) => home.Get(ProsperaSettings.OneOffSize) * 100L;

    /// <summary>
    /// The payments from before the recent weeks that recurring items stand for, whenever the items begin. As <see cref="RecurringAsync"/> has it for those in the weeks, an item
    /// stands for one a day: another alike on that day is other money then too.
    /// </summary>
    /// <param name="isAnswered">Whether someone answered about one. It isn't guessed at then.</param>
    /// <param name="categories">The category of each payment that has just one, for <see cref="InItsCategory"/>.</param>
    internal static HashSet<Guid> LikeItems(IReadOnlyList<RecurringItemEntity> items, IReadOnlyList<Candidate> older, PaymentMatch match, Func<Guid, bool>? isAnswered = null,
        IReadOnlyDictionary<Guid, Guid>? categories = null)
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

        var days = had.Select(h => (h.Item, On: (DateOnly?)h.On)).ToHashSet();
        List<Candidate> open = [.. older.Where(r => isAnswered?.Invoke(r.Id) != true)];
        if (older.Count > 0) StandFor(items, open, taken, days, older.Max(r => r.Date), match);
        if (categories is not null) taken.UnionWith(InItsCategory(items, open, taken, days, categories).Select(s => s.Id));
        return taken;
    }

    /// <summary>
    /// What an assistant is told of the gaps: nothing about tax, and of the others the kind, the name and the average, never the sentence or what was left out (ADR-0004). The sentences have
    /// single payments in them, with why they count or don't.
    /// </summary>
    internal static IReadOnlyList<Gap> ForAssistant(IEnumerable<Gap> gaps) => [.. gaps.Where(g => !AboutTax.Contains(g.Kind)).Select(g => g with { Message = "", OneOffs = [], Unsure = [], LatestId = null })];
}
