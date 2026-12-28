using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Holdings;
using Prospera.Server.Holdings.Reports;

namespace Prospera.UnitTests.Holdings;

/// <summary>A whole report against everything here, and taking one out again.</summary>
public sealed class ReportPlanTests
{
    private const long Unit = Whole.Unit, Dollar = Whole.Dollar;
    private static readonly DateOnly AsAt = new(2026, 12, 24);
    private static readonly Guid Mine = Guid.NewGuid(), Other = Guid.NewGuid(), Report = Guid.NewGuid();
    private static readonly Dictionary<string, HoldingEntryKind> NoAnswers = new(StringComparer.OrdinalIgnoreCase);

    private static ReportFile Sample => ReportFile.Read(ReportFileTests.Sample);

    private static IReadOnlyList<PlannedSecurity> Plan(ReportFile report, params KnownSecurity[] here) => ReportPlan.Of(report, Mine, here, NoAnswers, AsAt);

    private static HoldingEntryEntity Entry(HoldingEntryKind kind, DateOnly on, long units, long cents, Guid? account = null, Guid? other = null, Guid? report = null) => new()
    {
        Id = Guid.NewGuid(), AccountId = account ?? Mine, OtherAccountId = other, Kind = kind, Date = on, UnitsE8 = units * Unit, AmountCents = cents, CostBasis = CostBasis.Exact, ShareReportId = report,
    };

    private static KnownSecurity Known(string code, HoldingEntryEntity[] entries, SecurityPriceEntity[]? prices = null, params string[] past) => new(Guid.NewGuid(), code, past, entries, [], prices ?? []);

    private static SecurityPriceEntity Price(DateOnly on, long dollars, Guid? report = null) => new() { Date = on, PriceMicros = dollars * Dollar, Source = PriceSource.Typed, ShareReportId = report };

    [Fact]
    public void Everything_in_an_empty_Prospera_comes_in_as_the_report_has_it()
    {
        var plan = Plan(Sample);
        Assert.Equal(["KSM", "OGB", "WBI"], plan.Select(s => s.Plan.Code));
        Assert.All(plan, s => Assert.Equal((true, false, null), (s.CanComeIn, s.NeedsYes, s.Id)));
        Assert.All(plan.SelectMany(s => s.Plan.Entries), e => Assert.Equal(Mine, e.AccountId));
        Assert.Equal([12_340_000, 3_005_000, 45_678_901], plan.Select(s => s.Prices.Single(p => p.Date == AsAt).Micros));
    }

    [Fact]
    public void A_code_it_had_before_finds_the_same_security_unless_two_had_it()
    {
        var renamed = Known("KSN", [], null, "KSM");
        var plan = Plan(Sample, renamed);
        Assert.Equal((renamed.Id, "KSN"), (plan.Single(s => s.Id is not null).Id!.Value, plan.Single(s => s.Id is not null).Plan.Code));
        Assert.All(Plan(Sample, renamed, Known("KSO", [], null, "KSM")), s => Assert.Null(s.Id));
        // The one that has it now is the one.
        var now = Known("KSM", []);
        Assert.Equal(now.Id, Plan(Sample, renamed, now).Single(s => s.Id is not null).Id);
    }

    [Fact]
    public void A_price_that_is_here_or_is_far_from_the_last_does_not_come_in()
    {
        var kept = Plan(Sample, Known("OGB", [], [Price(AsAt, 3)])).Single(s => s.Plan.Code == "OGB");
        Assert.Empty(kept.Prices);
        Assert.Null(kept.FarPrice);
        var far = Plan(Sample, Known("OGB", [Entry(HoldingEntryKind.AlreadyOwn, new(2026, 12, 1), 200, 2_000_00)], [Price(new(2026, 12, 1), 10)])).Single(s => s.Plan.Code == "OGB");
        Assert.Equal((0, 3_005_000L, false), (far.Prices.Count, far.FarPrice!.Micros, far.HasNew));
    }

    [Fact]
    public void Units_another_account_sent_here_count_and_its_own_do_not()
    {
        var day = new DateOnly(2026, 12, 1);
        var here = Known("OGB", [Entry(HoldingEntryKind.AlreadyOwn, day, 500, 1_000_00, Other), Entry(HoldingEntryKind.TransferOut, day, 200, 0, Other, Mine)], [Price(day, 3)]);
        var bank = Plan(Sample, here).Single(s => s.Plan.Code == "OGB");
        Assert.Equal((0, 0L, 200 * Unit), (bank.Plan.Entries.Count, bank.Plan.OutByE8, bank.Plan.UnitsE8));
    }

    [Fact]
    public void Rows_of_two_broker_accounts_are_one_holding()
    {
        var report = Sample;
        var bank = report.Holdings.Single(h => h.Code == "OGB");
        // 200 at $2.50 and 100 at $4.00 are 300 at $3.00.
        report = report with { Holdings = [.. report.Holdings, bank with { Account = "NT0000002-001", UnitsE8 = 100 * Unit, AverageMicros = 4 * Dollar }] };
        Assert.Equal(2, report.Accounts);
        var entry = Assert.Single(Plan(report).Single(s => s.Plan.Code == "OGB").Plan.Entries);
        Assert.Equal((300 * Unit, 900_00L), (entry.UnitsE8, entry.AmountCents));
    }

    [Fact]
    public void What_does_not_end_at_the_reports_units_needs_a_yes()
    {
        var report = Sample;
        report = report with { Holdings = [.. report.Holdings.Select(h => h.Code == "KSM" ? h with { UnitsE8 = 100 * Unit } : h)] };
        var kestrel = Plan(report).Single(s => s.Plan.Code == "KSM");
        Assert.Equal((true, true, 50 * Unit), (kestrel.CanComeIn, kestrel.NeedsYes, kestrel.Plan.OutByE8));
    }

    [Fact]
    public void What_has_not_happened_yet_is_not_read()
    {
        var report = Sample.UpTo(new(2026, 6, 30));
        Assert.All(report.Holdings, h => Assert.Null(h.PriceMicros));
        Assert.All(report.Trades, t => Assert.True(t.Date <= new DateOnly(2026, 6, 30)));
        Assert.Equal(Sample.Trades.Count, report.Trades.Count + report.Unreadable.Count);
        Assert.True(report.HasAllHoldings);
    }

    [Fact]
    public void Taking_a_report_out_leaves_what_is_not_its_own()
    {
        var day = new DateOnly(2026, 11, 2);
        var (its, typed) = (Entry(HoldingEntryKind.Buy, day, 10, 100_00, report: Report), Entry(HoldingEntryKind.Buy, day, 5, 50_00));
        var removal = ReportRemoval.Of(Report, [its, typed], [], [Price(AsAt, 11, Report), Price(AsAt.AddDays(1), 12)]);
        Assert.Same(its, Assert.Single(removal.Entries));
        Assert.Equal((1, null), (removal.Prices.Count, removal.Problem));
    }

    [Fact]
    public void A_later_sale_that_needs_its_units_stops_it()
    {
        var removal = ReportRemoval.Of(Report, [Entry(HoldingEntryKind.Buy, new(2026, 11, 2), 10, 100_00, report: Report), Entry(HoldingEntryKind.Sell, AsAt, 4, 50_00)], [], []);
        Assert.Equal(BookProblem.TooFewUnits, removal.Problem);
    }

    [Fact]
    public void A_price_that_something_else_rests_on_stays()
    {
        var day = new DateOnly(2026, 11, 2);
        // What they cost isn't known, so nothing else says what they are worth.
        var typed = Entry(HoldingEntryKind.AlreadyOwn, day, 10, 0);
        typed.CostBasis = CostBasis.NotKnown;
        var removal = ReportRemoval.Of(Report, [typed], [], [Price(day, 11, Report)]);
        Assert.Equal((0, null), (removal.Prices.Count, removal.Problem));
    }
}
