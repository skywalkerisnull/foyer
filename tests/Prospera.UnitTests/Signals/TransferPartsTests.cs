using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>One transfer can reach two accounts of one budget, and its two sides can have an answer each. In the forecast it is one payment.</summary>
public class TransferPartsTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private static readonly Weeks Recent = new(Today.AddDays(-91), Today.AddDays(-1));
    private static readonly Guid From = Guid.NewGuid(), Main = Guid.NewGuid(), Second = Guid.NewGuid();

    /// <summary>$3,000 that left, marked as one, and arrived as $2,000 on the budget's main account and $1,000 on its second one, each marked too. Both count on the main one.</summary>
    /// <param name="apart">How many days before it left the second was dated.</param>
    private static (Guid Left, IReadOnlyList<Payment> Payments) Split(int daysAgo, int apart = 0)
    {
        var on = Today.AddDays(-daysAgo);
        var left = new MarkedSide(Guid.NewGuid(), on, 3_000_00, From, Main, Arrived: false);
        var moves = BothSides.Join([left, new(Guid.NewGuid(), on, 2_000_00, From, Main, Arrived: true), new(Guid.NewGuid(), on.AddDays(-apart), 1_000_00, From, Second, Arrived: true)], Usual.Transfers);
        Assert.Equal(2, moves.Count);
        return (left.Id, PlanBuilder.OneWay(From, moves.Select(m => (m.On, m.Cents, m.From, To: Main, m.Left!.Id))));
    }

    private static PaymentFlow Moved(IReadOnlyList<Payment> payments) => new("", false, payments, Recent, Today.AddDays(-7 * 104), IsTransfer: true);

    /// <summary>120 days ago it is in the weeks before some of the past days that are stood on.</summary>
    [Theory]
    [InlineData(120, 0)]
    [InlineData(120, 1)]
    [InlineData(20, 0)]
    [InlineData(20, 1)]
    public void A_transfer_that_reached_two_accounts_of_a_budget_is_one(int daysAgo, int apart)
    {
        var (left, payments) = Split(daysAgo, apart);

        var signal = SignalFinder.Find([Moved(payments)], []).Flows[0];

        var one = Assert.Single(payments);
        Assert.Equal((left, 3_000_00, Today.AddDays(-daysAgo - apart)), (one.Id, one.Cents, one.On));
        Assert.Equal(daysAgo < 91 ? 1 : 0, signal.LeftOut.Count);
    }

    /// <summary>What pays a loan without terms isn't judged, so it is all there.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Where_nothing_is_judged_it_counts_whole(int apart)
    {
        var whole = PlanBuilder.Whole(Moved(Split(20, apart).Payments));

        Assert.Equal((3_000_00, 1), (whole.Goes.Cents, whole.Goes.Counted.Count));
    }

    /// <summary>What it paid back comes off all of it, whichever account it reached.</summary>
    [Fact]
    public void What_it_paid_back_comes_off_both_parts()
    {
        var (on, id) = (Today.AddDays(-20), Guid.NewGuid());

        var one = Assert.Single(PlanBuilder.OneWay(From, [(on, 2_000_00, From, Main, id), (on, 1_000_00, From, Main, id), (on, -2_500_00, From, Main, id)]));

        Assert.Equal((id, 500_00), (one.Id, one.Cents));
    }

    /// <summary>$5,000 to keep and $3,000 that only paid back, on one day, besides $100 a week. The $5,000 is all there, so to happen again once a year it counts for $96.15 a week.</summary>
    [Fact]
    public void What_one_paid_back_comes_off_no_other_of_the_day()
    {
        var (on, keep, back) = (Today.AddDays(-20), Guid.NewGuid(), Guid.NewGuid());
        var payments = PlanBuilder.OneWay(From, [.. Enumerable.Range(0, 52).Select(w => (Today.AddDays((-7 * w) - 3), 100_00L, From, Main, Guid.NewGuid())),
            (on, 5_000_00, From, Main, keep), (on, 3_000_00, From, Main, back), (on, -3_000_00, From, Main, back)]);
        var flow = Moved(payments) with { Since = Today.AddDays(-7 * 52) };

        Assert.Equal((keep, 5_000_00), Assert.Single(SignalFinder.Find([flow], []).Flows[0].LeftOut) is var left ? (left.Payment.Id, left.Payment.Cents) : default);
        Assert.InRange(SignalFinder.Find([flow], [], answers: new Dictionary<Guid, PaymentSaid> { [keep] = PaymentSaid.Again }).Flows[0].For(1), 196_00, 196_50);
    }

    /// <summary>What a transfer that isn't there paid back is less moved, or money would be made from nothing. It makes no other transfer smaller.</summary>
    [Fact]
    public void What_paid_back_without_its_transfer_does_not_go_missing()
    {
        var (on, other, gone) = (Today.AddDays(-20), Guid.NewGuid(), Guid.NewGuid());

        var both = PlanBuilder.OneWay(From, [(on, 5_000_00, From, Main, other), (on, -3_000_00, From, Main, gone)]);

        Assert.Equal([(gone, -3_000_00L), (other, 5_000_00L)], both.Select(p => (p.Id, p.Cents)).OrderBy(p => p.Cents));
    }

    /// <summary>One part arrived on the last day, before the bank had it leave, and the other the day after. The records go to the last day, and the transfer is in them whole or not at all.</summary>
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    public void At_the_end_of_the_weeks_a_transfer_is_there_whole_or_not(int daysAfter, int parts)
    {
        var left = new MarkedSide(Guid.NewGuid(), Today.AddDays(daysAfter - 1), 3_000_00, From, Main, Arrived: false);
        var moves = BothSides.Join([left, new(Guid.NewGuid(), left.On.AddDays(-1), 2_000_00, From, Main, Arrived: true), new(Guid.NewGuid(), left.On, 1_000_00, From, Second, Arrived: true)], Usual.Transfers);

        var until = PlanBuilder.Until(moves, Today.AddDays(-1));

        Assert.Equal((2, parts), (moves.Count, until.Count));
        Assert.All(until, m => Assert.Equal((left.Id, Today.AddDays(-1)), (m.Id, m.On)));
    }

    /// <summary>Two sides that are marked but not linked have an answer each, so what is taken back must be the one there is.</summary>
    [Fact]
    public void An_answer_is_told_with_the_transaction_it_is_on()
    {
        var (left, arrived) = (Guid.NewGuid(), Guid.NewGuid());
        var flow = Moved([new(left, From, Today.AddDays(-20), 3_000_00, "")]);
        var answers = new Dictionary<Guid, PaymentAnswerEntity> { [left] = new() { TransactionId = arrived, Answer = PaymentSaid.OneOff, Version = 7 } };
        var signal = SignalFinder.Find([flow], [], answers: answers.ToDictionary(a => a.Key, a => a.Value.Answer)).Flows[0];

        var one = Assert.Single(PlanBuilder.AnsweredIn([(signal, (Main, From))], answers));

        Assert.Equal((arrived, 7u, From, Main, false), (one.Id, one.Version, one.From!.Value, one.To!.Value, one.IsOtherAnswered));
        Assert.True(Assert.Single(PlanBuilder.AnsweredIn([(signal, (Main, From))], answers, new HashSet<Guid> { left })).IsOtherAnswered);
    }

    /// <summary>One arrival can be of two that left. Its answer is one, with one way back.</summary>
    [Fact]
    public void An_arrival_of_two_that_left_has_one_answer()
    {
        var (first, second, arrived) = (Guid.NewGuid(), Guid.NewGuid(), new PaymentAnswerEntity { TransactionId = Guid.NewGuid(), Answer = PaymentSaid.OneOff });
        var flow = Moved([new(first, From, Today.AddDays(-20), 1_500_00, ""), new(second, From, Today.AddDays(-19), 1_000_00, "")]);
        var answers = new Dictionary<Guid, PaymentAnswerEntity> { [first] = arrived, [second] = arrived };
        var signal = SignalFinder.Find([flow], [], answers: answers.ToDictionary(a => a.Key, a => a.Value.Answer)).Flows[0];

        var one = Assert.Single(PlanBuilder.AnsweredIn([(signal, (From, Main))], answers));

        Assert.Equal((arrived.TransactionId, 2_500_00, Today.AddDays(-20)), (one.Id, one.Cents, one.On));
    }
}
