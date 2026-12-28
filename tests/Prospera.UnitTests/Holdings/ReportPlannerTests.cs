using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Holdings;
using Prospera.Server.Holdings.Reports;

namespace Prospera.UnitTests.Holdings;

public sealed class ReportPlannerTests
{
    private const long Unit = Whole.Unit, Dollar = Whole.Dollar;
    private static readonly DateOnly AsAt = new(2026, 12, 24);
    private static readonly Dictionary<string, HoldingEntryKind> NoAnswers = new(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Units_that_the_trades_do_not_explain_came_before_them()
    {
        // 200 bought and 50 sold leaves 150, which is what the report has.
        var kestrel = Sample("KSM");
        Assert.Equal([HoldingEntryKind.Buy, HoldingEntryKind.Sell], kestrel.Entries.Select(e => e.Kind));
        Assert.Equal((null, 0L, null), (kestrel.Before, kestrel.OutByE8, kestrel.Problem));

        // 30.5 came in the trades, and the report has 80.5.
        var wattle = Sample("WBI");
        Assert.Equal((new DateOnly(2026, 6, 30), 50 * Unit, CostBasis.Estimate), (wattle.Before!.Date, wattle.Before.UnitsE8, wattle.Before.CostBasis));
        // 80.5 at $40 is $3,220.00, less $1,329.95 and $21.01.
        Assert.Equal(186_904, wattle.Before.AmountCents);
        Assert.Equal((0L, null), (wattle.OutByE8, wattle.Problem));

        var bank = Sample("OGB");
        Assert.Equal((AsAt, 200 * Unit, 50_000L), (bank.Before!.Date, bank.Before.UnitsE8, bank.Before.AmountCents));
        Assert.Equal(3_005_000, Assert.Single(bank.Prices).Micros);
    }

    [Fact]
    public void The_amount_is_what_was_settled_or_else_the_value_with_its_fees()
    {
        var trades = Sample("KSM").Entries.Concat(Sample("WBI").Entries.Where(e => e.Kind != HoldingEntryKind.AlreadyOwn)).ToList();
        Assert.Equal([(201_495L, 1_495L), (56_000L, 1_500L), (2_101L, 0L), (132_995L, 995L)], trades.Select(e => (e.AmountCents, e.BrokerageCents)));
    }

    [Fact]
    public void The_same_report_again_adds_nothing()
    {
        foreach (var code in new[] { "KSM", "WBI", "OGB" })
        {
            var first = Sample(code);
            var again = Sample(code, [.. first.Entries.Select(Kept)]);
            Assert.Empty(again.Entries);
            Assert.Equal((first.Entries.Count(e => e.Kind != HoldingEntryKind.AlreadyOwn), 0L), (again.AlreadyHere, again.OutByE8));
        }
    }

    [Fact]
    public void Two_equal_trades_in_a_report_are_two_and_one_that_is_here_stands_for_one()
    {
        ReportTrade[] trades = [Trade(4, "Buy", 10, 10_000), Trade(4, "Buy", 10, 10_000)];
        Assert.Equal(2, Plan(Held(20), trades).Entries.Count);
        var here = Kept(Plan(Held(20), trades[..1]).Entries.Single(e => e.Kind == HoldingEntryKind.Buy));
        var plan = Plan(Held(20), trades, [here]);
        Assert.Equal((1, 1, 0L), (plan.AlreadyHere, plan.Entries.Count, plan.OutByE8));
    }

    [Fact]
    public void A_word_nobody_has_explained_is_asked_about_and_nothing_is_made_up_until_then()
    {
        ReportTrade[] trades = [Trade(4, "Buy", 10, 10_000), Trade(5, "Scrip merger", 5, 0)];
        var asked = Plan(Held(15), trades);
        Assert.Equal(["Scrip merger"], asked.Unknown);
        Assert.Null(asked.Before);
        Assert.Equal(-5 * Unit, asked.OutByE8);

        var told = Plan(Held(15), trades, answers: new() { ["SCRIP MERGER"] = HoldingEntryKind.TransferIn });
        Assert.Equal((0, 0L, null), (told.Unknown.Count, told.OutByE8, told.Before));
        var leftOut = Plan(Held(15), trades, answers: new() { ["scrip merger"] = HoldingEntryKind.Unspecified });
        Assert.Equal((1, 5 * Unit), (leftOut.LeftOut, leftOut.Before!.UnitsE8));
    }

    [Fact]
    public void Too_many_units_are_said_and_not_corrected()
    {
        var plan = Plan(Held(8), [Trade(4, "Buy", 10, 10_000)]);
        Assert.Equal((2 * Unit, null), (plan.OutByE8, plan.Before));
        // One that isn't on the sheet of holdings is held no more.
        Assert.Equal(10 * Unit, Plan(null, [Trade(4, "Buy", 10, 10_000)]).OutByE8);
        Assert.Equal(0, ReportPlanner.Plan("KSM", null, hasHoldings: false, [Trade(4, "Buy", 10, 10_000)], NoAnswers, [], [], [], AsAt).OutByE8);
    }

    [Fact]
    public void What_was_all_sold_was_there_before_at_a_cost_nobody_knows()
    {
        var plan = Plan(null, [Trade(4, "Sell", 10, 12_000)]);
        Assert.Equal((10 * Unit, CostBasis.NotKnown, 0L, null), (plan.Before!.UnitsE8, plan.Before.CostBasis, plan.OutByE8, plan.Problem));
    }

    /// <summary>
    /// Any history, cut off anywhere: the report's part of it and what is worked out for before it always come to the units held, can be kept, and add nothing the second time.
    /// </summary>
    [Fact]
    public void Any_part_of_a_history_comes_to_what_is_held()
    {
        var random = new Random(28);
        for (var round = 0; round < 3_000; round++)
        {
            var (units, trades) = (0L, new List<ReportTrade>());
            for (var i = 0; i < random.Next(1, 14); i++)
            {
                var sells = units > 0 && random.Next(3) == 0;
                var some = (sells ? random.NextInt64(1, units / Unit + 1) : random.Next(1, 300)) * Unit;
                if (sells && random.Next(4) == 0) some = units;
                units += sells ? -some : some;
                trades.Add(Trade(i / 2, sells ? "Sell" : random.Next(5) == 0 ? "DRP" : "Buy", some / Unit, random.Next(500, 900_000)));
            }

            var shown = trades[random.Next(trades.Count)..];
            var held = units == 0 ? null : Held(units / Unit);
            var plan = Plan(held, [.. shown]);
            Assert.True(plan is { OutByE8: 0, Problem: null }, $"round {round}: {plan.OutByE8}, {plan.Problem}");
            Assert.Empty(Plan(held, [.. shown], [.. plan.Entries.Select(Kept)]).Entries);
        }
    }

    private static SecurityPlan Sample(string code, HoldingEntryEntity[]? here = null)
    {
        var report = ReportFile.Read(ReportFileTests.Sample);
        return ReportPlanner.Plan(code, report.Holdings.Single(h => h.Code == code), true, [.. report.Trades.Where(t => t.Code == code)], NoAnswers, here ?? [], [], [], AsAt);
    }

    private static SecurityPlan Plan(ReportHolding? held, ReportTrade[] trades, HoldingEntryEntity[]? here = null, Dictionary<string, HoldingEntryKind>? answers = null) =>
        ReportPlanner.Plan("KSM", held, true, trades, answers is null ? NoAnswers : new(answers, StringComparer.OrdinalIgnoreCase), here ?? [], [], [], AsAt);

    private static ReportHolding Held(long units) => new(3, "A", "KSM", "Kestrel Mining", units * Unit, 12 * Dollar, AsAt, 10 * Dollar);

    private static ReportTrade Trade(int day, string word, long units, long cents) =>
        new(3, "A", "KSM", "Kestrel Mining", new DateOnly(2026, 3, 1).AddDays(day), word, null, units * Unit, false, null, cents, 0, cents);

    private static HoldingEntryEntity Kept(HoldingEntryEntity entry) => new()
    {
        Id = Guid.CreateVersion7(), Kind = entry.Kind, Date = entry.Date, UnitsE8 = entry.UnitsE8, AmountCents = entry.AmountCents, BrokerageCents = entry.BrokerageCents,
        CostBasis = entry.CostBasis, Reference = entry.Reference,
    };
}
