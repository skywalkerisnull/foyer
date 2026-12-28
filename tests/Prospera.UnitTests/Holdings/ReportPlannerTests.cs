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
            Assert.Equal((first.Entries.Count(e => e.Kind != HoldingEntryKind.AlreadyOwn), 0L), (again.Here.Count, again.OutByE8));
        }
    }

    [Fact]
    public void Two_equal_trades_in_a_report_are_two_and_one_that_is_here_stands_for_one()
    {
        ReportTrade[] trades = [Trade(4, "Buy", 10, 10_000), Trade(4, "Buy", 10, 10_000)];
        Assert.Equal(2, Plan(Held(20), trades).Entries.Count);
        var here = Kept(Plan(Held(20), trades[..1]).Entries.Single(e => e.Kind == HoldingEntryKind.Buy));
        var plan = Plan(Held(20), trades, [here]);
        Assert.Equal((1, 1, 0L), (plan.Here.Count, plan.Entries.Count, plan.OutByE8));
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
        // Very likely the same five.
        Assert.Contains(ShareBeforeDoubt.LeftOut, leftOut.Doubts);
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

    [Fact]
    public void A_correction_leaves_nothing_to_work_back_from()
    {
        var correction = new HoldingEntryEntity { Id = Guid.CreateVersion7(), Kind = HoldingEntryKind.Correction, Date = new(2026, 3, 3), UnitsE8 = 5 * Unit };
        var plan = Plan(Held(40), [Trade(4, "Buy", 10, 10_000)], [correction]);
        Assert.Null(plan.Before);
        Assert.NotEqual(0, plan.OutByE8);
    }

    [Fact]
    public void Equal_references_are_matched_before_anything_that_only_looks_the_same()
    {
        // The one with the reference, typed without its brokerage, looks just like the other row.
        ReportTrade[] trades = [Trade(4, "Buy", 10, 10_500) with { Reference = "A2" }, Trade(4, "Buy", 10, 10_000)];
        HoldingEntryEntity[] here = [Bought(10, 10_000, "A2"), Bought(10, 10_000, null)];
        foreach (var order in new[] { trades, [.. trades.Reverse()] })
        {
            var plan = Plan(Held(20), order, here);
            Assert.Equal((2, 0, 0), (plan.Here.Count, plan.Entries.Count, plan.Repeats.Count));
        }
    }

    [Fact]
    public void A_reference_says_it_is_the_same_only_on_the_same_day()
    {
        var plan = Plan(Held(20), [Trade(4, "Buy", 10, 10_000) with { Reference = "0" }], [Bought(10, 9_000, "0", day: 1)]);
        Assert.Equal((0, 1), (plan.Here.Count, plan.Entries.Count));
    }

    [Fact]
    public void A_trade_that_differs_only_in_its_amount_may_be_here_already()
    {
        var typed = Bought(10, 9_005, null);
        var plan = Plan(Held(10), [Trade(4, "Buy", 10, 10_000)], [typed]);
        var repeat = Assert.Single(plan.Repeats);
        Assert.Equal((10_000L, 9_005L), (repeat.New.AmountCents, repeat.Here.AmountCents));
    }

    [Fact]
    public void A_row_that_is_here_with_other_units_or_another_amount_is_said_to_differ()
    {
        var row = Trade(4, "Buy", 10, 10_000) with { Reference = "A2" };
        Assert.Empty(Plan(Held(10), [row], [Bought(10, 10_000, "A2")]).Differing);
        var differs = Plan(Held(10), [row], [Bought(10, 9_000, "A2")]);
        Assert.Equal((10_000L, 9_000L), (Assert.Single(differs.Differing).New.AmountCents, differs.Differing[0].Here.AmountCents));
        Assert.Equal(12 * Unit, Assert.Single(Plan(Held(12), [row], [Bought(12, 10_000, "A2")]).Differing).Here.UnitsE8);
        Assert.Empty(differs.Entries);
    }

    [Fact]
    public void A_buy_with_a_minus_takes_one_back_and_does_not_come_in()
    {
        ReportTrade[] trades = [Trade(4, "Buy", 10, 10_000), Trade(5, "Buy", 10, 10_000) with { IsMinus = true, Row = 9 }, Trade(6, "Buy", 5, 5_000)];
        var plan = Plan(Held(5), trades);
        Assert.Equal([9], plan.Reversed);
        Assert.Equal((2, 10 * Unit), (plan.Entries.Count, plan.OutByE8));
        // Nothing is made up for it.
        Assert.Null(Plan(Held(50), trades).Before);
    }

    [Theory]
    // Bought 100 at $10, two for one since. The price fell by half, though it rose a little after.
    [InlineData(100, 200, 550, 500, true)]
    // 40 were there before, 280 now: only the price tells.
    [InlineData(100, 280, 500, null, true)]
    // Three for two moves the price less, but nothing is left of the cost.
    [InlineData(100, 150, 667, 666, true)]
    // 100 were there before.
    [InlineData(100, 200, 1_050, 1_000, false)]
    [InlineData(100, 170, 700, null, false)]
    // No average, so nothing says that they cost anything.
    [InlineData(100, 200, 700, null, true)]
    // No price to go by: just as many as a split would give, and not.
    [InlineData(100, 200, null, null, true)]
    [InlineData(100, 170, null, null, false)]
    public void Units_that_a_split_would_explain_are_asked_about(long bought, long now, int? priceCents, int? averageCents, bool isAsked)
    {
        var held = Held(now) with { PriceMicros = priceCents * Dollar / 100, PricedOn = priceCents is null ? null : AsAt, AverageMicros = averageCents * Dollar / 100 };
        var plan = Plan(held, [Trade(4, "Buy", bought, bought * 1_000)]);
        Assert.Equal((now - bought) * Unit, plan.Before!.UnitsE8);
        Assert.Equal(isAsked ? [ShareBeforeDoubt.Split] : [], plan.Doubts);
    }

    [Theory]
    // 100 for $10,019.95, two for one since, and it rose to $70. The average as it is, in cents, and not given.
    [InlineData(100, 1_001_995, 200, 70, 50_099_800, true)]
    [InlineData(100, 1_001_995, 200, 70, 50_100_000, true)]
    [InlineData(100, 1_001_995, 200, 70, null, true)]
    // Three for two.
    [InlineData(100, 1_001_995, 150, 95, 66_799_700, true)]
    [InlineData(100, 1_001_995, 150, 95, 66_800_000, true)]
    [InlineData(100, 1_001_995, 150, 95, null, true)]
    // Seven for two is no ratio that is looked for, but they cost next to nothing all the same.
    [InlineData(100, 1_001_995, 350, 70, 28_630_000, true)]
    // 100 were there before and cost $4,000, or $700, which is little for what they are worth.
    [InlineData(100, 1_001_995, 200, 70, 70_099_800, false)]
    [InlineData(100, 1_001_995, 200, 70, 53_599_800, false)]
    public void A_split_shows_however_the_average_is_rounded(long bought, long cents, long now, long price, int? averageMicros, bool isAsked) =>
        Assert.Equal(isAsked, Split([Trade(4, "Buy", bought, cents)], now, price * Dollar, averageMicros));

    [Fact]
    public void A_cost_that_may_be_all_rounding_is_no_proof_that_units_were_there_before()
    {
        // 10 bought, and a great many more after the split. The average of $1.00 leaves $10 for 10 units, where the rounding alone may be $50.
        Assert.True(Split([Trade(4, "Buy", 10, 1_000), Trade(9, "Buy", 9_980, 998_000)], 10_000, 1_020_000, 1_000_000));
        // The same of 7 units, which no split gives.
        Assert.False(Split([Trade(4, "Buy", 10, 1_000), Trade(9, "Buy", 9_983, 998_300)], 10_000, 1_020_000, 1_000_000));
        // Written to the millionth, it isn't rounding.
        Assert.False(Split([Trade(4, "Buy", 10, 1_000), Trade(9, "Buy", 9_980, 998_000)], 10_000, 1_020_000, 1_000_001));
    }

    [Fact]
    public void What_was_sold_first_was_there_before_and_is_no_split()
    {
        // All 10 sold, which leaves no cost to go by, and 10 bought again.
        Assert.False(Split([Trade(4, "Sell", 10, 10_000), Trade(9, "Buy", 10, 10_000)], 10, 100 * Dollar, 100_000_000));
        // Of 20 that were there 10 are of a split, or were there too.
        Assert.True(Split([Trade(4, "Sell", 10, 10_000), Trade(9, "Buy", 10, 10_000)], 20, 100 * Dollar, null));
    }

    [Fact]
    public void A_cheap_holding_with_no_trades_is_no_split()
    {
        var plan = Plan(Held(200) with { AverageMicros = Dollar / 100, PriceMicros = 70 * Dollar }, []);
        Assert.Equal((200 * Unit, 0), (plan.Before!.UnitsE8, plan.Doubts.Count));
    }

    private static bool Split(ReportTrade[] trades, long now, long priceMicros, long? averageMicros) =>
        Plan(Held(now) with { PriceMicros = priceMicros, AverageMicros = averageMicros }, trades).Doubts.Contains(ShareBeforeDoubt.Split);

    private static HoldingEntryEntity Bought(long units, long cents, string? reference, int day = 4) =>
        new() { Id = Guid.CreateVersion7(), Kind = HoldingEntryKind.Buy, Date = new DateOnly(2026, 3, 1).AddDays(day), UnitsE8 = units * Unit, AmountCents = cents, CostBasis = CostBasis.Exact, Reference = reference };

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
