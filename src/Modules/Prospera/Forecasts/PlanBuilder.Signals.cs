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
internal sealed record LargeOnce(DateOnly On, long Cents, LeftOutFor Why, string Category);

/// <param name="WeeklyOffCents">How far off it would have been, a week, over all the household's averages together.</param>
/// <param name="Since">When it last stopped or began again. Null is all along.</param>
internal sealed record JudgedStep(Step Step, bool IsUsed, DateOnly? Since, long WeeklyOffCents);

/// <summary>How well the averages would have done on past days, each way there is.</summary>
/// <param name="Days">How many days were stood on.</param>
internal sealed record Judged(IReadOnlyList<JudgedStep> Steps, int Days)
{
    public static Judged? Of(Signals.HouseholdSignals found)
    {
        if (found.Stands < Signals.Hindsight.LeastStands || found.Steps is not [var sizes, var levels]) return null;
        return new([new(Step.PlainAverage, false, null, Weekly(found.Plain)), new(Step.Recent, true, null, Weekly(sizes.Without)),
            new(sizes.Step, sizes.IsUsed, sizes.Since, Weekly(sizes.With)), new(levels.Step, levels.IsUsed, levels.Since, Weekly(levels.With))], found.Stands);

        long Weekly(Signals.Errors errors) => (long)(errors.OffCents / (found.Stands * Signals.Hindsight.WeeksJudged));
    }
}

public sealed partial class PlanBuilder
{
    /// <summary>One of the flows an average is made of, and for spending and income the lines of it in the recent weeks.</summary>
    private sealed record SplitFlow(Signals.PaymentFlow Flow, IReadOnlyList<HistoryLine> Lines);

    /// <summary>What moved between two accounts. The flows, one from each, are only there when they are averaged.</summary>
    private sealed record PairMoves(Guid One, Guid Two, IReadOnlyList<(DateOnly Date, long Cents, Guid From, Guid To)> Moves, SplitFlow? Forward, SplitFlow? Backward);

    /// <summary>The flows of one average whose figures are of the same weeks.</summary>
    private sealed record SameWeeks(Weeks Weeks, IReadOnlyList<(SplitFlow Of, Signals.FlowSignal Signal)> Flows)
    {
        public IEnumerable<HistoryLine> Lines => Flows.SelectMany(f => f.Of.Lines).Where(l => l.Date >= Weeks.From && l.Date <= Weeks.To);

        public IEnumerable<Payment> Payments => Flows.SelectMany(f => f.Of.Flow.Payments).Where(p => p.On >= Weeks.From && p.On <= Weeks.To);

        public long Counted(Guid payment) => Flows.Sum(f => f.Signal.Goes.Counted.GetValueOrDefault(payment));
    }

    /// <summary>What a budget earns or spends, or what moves one way between two accounts, by its flows. One that changed is of fewer weeks than the others.</summary>
    private sealed record Average(IReadOnlyList<(SplitFlow Of, Signals.FlowSignal Signal)> Flows)
    {
        public IReadOnlyList<long> Once { get; } = [.. Flows.SelectMany(f => f.Signal.Goes.Once)];
        public IReadOnlyList<long> Unsure { get; } = [.. Flows.SelectMany(f => f.Signal.Goes.Unsure)];
        public IReadOnlyList<long> Seldom { get; } = [.. Flows.SelectMany(f => f.Signal.Goes.Seldom)];

        /// <summary>The one-offs, oldest first. What came before a change isn't one.</summary>
        public IReadOnlyList<LargeOnce> LeftOut { get; } = [.. Flows.SelectMany(f => f.Signal.LeftOut.Where(l => l.Why != LeftOutFor.BeforeTheChange).Select(l => new LargeOnce(l.Payment.On, Math.Abs(l.Payment.Cents), l.Why, f.Signal.Flow.Name))).OrderBy(o => o.On)];

        /// <summary>What it all comes to over some weeks.</summary>
        public long For(Weeks weeks) => Flows.Sum(f => f.Signal.For(weeks.Count));

        /// <summary>
        /// Works something out for those of the same weeks, each over its own, and gives what that comes to over others. What a recurring item stands for must come off the
        /// same weeks that its payments are averaged over.
        /// </summary>
        public long Over(Weeks weeks, Func<SameWeeks, long> of) => Flows.GroupBy(f => f.Signal.Over).Sum(g => Rates.Portion(of(new(g.Key, [.. g])), weeks.Count, g.Key.Count));
    }

    internal static Signals.Caution CautionOf(HomeChoices home) => Enum.Parse<Signals.Caution>(home.Get(ProsperaSettings.UnusualCaution));

    /// <summary>What changed, never whose or what for beyond the category's name.</summary>
    private static string WhatIs(Signals.PaymentFlow flow) => (flow.MoneyOut, flow.Name) switch
    {
        (true, "") => "Spending without a category",
        (false, "") => "Money in without a category",
        (true, var name) => name,
        (false, var name) => $"Money in as {name}",
    };

    private static void TellChange(Signals.FlowSignal signal, string what, Guid? account, List<Gap> gaps)
    {
        if (signal.Change is not { } change) return;
        var (before, now, on) = (Web.MoneyText.Dollars(change.FromWeeklyCents), Web.MoneyText.Dollars(change.ToWeeklyCents), Date(change.On));
        gaps.Add(new(ForecastGapKind.LevelChanged, what, change switch
        {
            { ToWeeklyCents: 0 } => $"{what}, besides what is recurring, came to about {before} a week until {on}, and to nothing since, so it is taken to be over.",
            { FromWeeklyCents: 0 } => $"{what} began in the week of {on}, and comes to about {now} a week, so the forecast goes by the weeks since.",
            _ => $"{what} went from about {before} a week to {now} in the week of {on}, so the forecast goes by the weeks since.",
        }, account, WeeklyCents: change.ToWeeklyCents, Over: signal.Over) { Before = (change.On, change.FromWeeklyCents) });
    }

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

    /// <summary>What an assistant is told of the gaps: neither what is about tax, nor what was left out, what changed or why (ADR-0004). That something was left out it may know, not what.</summary>
    internal static IReadOnlyList<Gap> ForAssistant(IEnumerable<Gap> gaps) => [.. gaps.Where(g => !AboutTax.Contains(g.Kind) && g.Kind != ForecastGapKind.LevelChanged)
        .Select(g => g.Kind is ForecastGapKind.OneOffSpendingLeftOut or ForecastGapKind.OneOffIncomeLeftOut or ForecastGapKind.OneOffTransferLeftOut ? g with { Message = "", OneOffs = [] } : g)];
}
