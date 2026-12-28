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

    private static ReportRemoval Remove(HoldingEntryEntity[] entries, SecurityPriceEntity[] prices) => ReportRemoval.Of(Report, entries, [], prices, new HashSet<Guid>(), new HashSet<DateOnly>());

    private static ReportHolding Held(string code, long units, DateOnly priced) => new(3, "A", code, code, units * Unit, 12 * Dollar, priced, 10 * Dollar);

    private static ReportTrade Trade(string code, int day, string word, long units) =>
        new(3, "A", code, code, new DateOnly(2026, 11, 30).AddDays(day), word, null, units * Unit, false, null, 500_00, 0, 500_00);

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
        var removal = Remove([its, typed], [Price(day.AddDays(-1), 11, Report), Price(AsAt.AddDays(1), 12)]);
        Assert.Same(its, Assert.Single(removal.Entries));
        Assert.Equal((1, null), (removal.Prices.Count, removal.Problem));
    }

    [Fact]
    public void What_another_account_holds_keeps_its_price()
    {
        var day = new DateOnly(2026, 11, 2);
        var removal = Remove([Entry(HoldingEntryKind.Buy, day, 10, 100_00, report: Report), Entry(HoldingEntryKind.Buy, day, 5, 50_00, Other)], [Price(AsAt, 11, Report)]);
        Assert.Equal((1, 0, null), (removal.Entries.Count, removal.Prices.Count, removal.Problem));
    }

    [Fact]
    public void What_another_report_rests_on_stays()
    {
        var day = new DateOnly(2026, 11, 2);
        var (old, shared) = (Entry(HoldingEntryKind.Buy, day, 10, 100_00, report: Report), Entry(HoldingEntryKind.Buy, AsAt, 5, 50_00, report: Report));
        var removal = ReportRemoval.Of(Report, [old, shared], [], [], new HashSet<Guid> { shared.Id }, new HashSet<DateOnly>());
        Assert.Same(old, Assert.Single(removal.Entries));
    }

    [Fact]
    public void A_report_rests_on_all_that_makes_up_its_units_and_on_no_more_when_they_disagree()
    {
        var bank = Sample.Holdings.Single(h => h.Code == "OGB");
        var report = Sample with { Holdings = [bank], Trades = [] };
        var (its, typed, later) = (Entry(HoldingEntryKind.AlreadyOwn, new(2026, 3, 1), 150, 300_00, report: Report), Entry(HoldingEntryKind.Buy, new(2026, 4, 1), 50, 100_00), Entry(HoldingEntryKind.Buy, new(2026, 12, 27), 5, 15_00, report: Report));
        Assert.Equal([its.Id], Plan(report, Known("OGB", [its, typed, later])).Single().RestsOn);
        Assert.Empty(Plan(report, Known("OGB", [its, Entry(HoldingEntryKind.Buy, new(2026, 5, 1), 90, 100_00)])).Single(s => s.Plan.OutByE8 != 0).RestsOn);
    }

    [Fact]
    public void Units_are_as_at_the_reports_last_day_whatever_day_a_price_is_of()
    {
        // 150 held, 50 of them bought the day after the price.
        var kestrel = One(150, 23, [Trade("KSM", 24, "Buy", 50)]);
        Assert.Equal((100 * Unit, 0L, false), (kestrel.Plan.Before!.UnitsE8, kestrel.Plan.OutByE8, kestrel.NeedsYes));
        Assert.Equal(new DateOnly(2026, 12, 23), Assert.Single(kestrel.Prices).Date);
        // The buy was typed before.
        kestrel = One(150, 23, [Trade("KSM", 24, "Buy", 50)], Entry(HoldingEntryKind.Buy, AsAt, 50, 500_00));
        Assert.Equal((1, 100 * Unit, 0L), (kestrel.Plan.Here.Count, Assert.Single(kestrel.Plan.Entries).UnitsE8, kestrel.Plan.OutByE8));
        // Sold after it.
        kestrel = One(100, 23, [Trade("KSM", 24, "Sell", 50)]);
        Assert.Equal((150 * Unit, 0L), (kestrel.Plan.Before!.UnitsE8, kestrel.Plan.OutByE8));
        // Suspended since June, with a buy typed after that. The day is another security's.
        kestrel = One(100, -180, [Trade("OGB", 24, "Buy", 5)], Entry(HoldingEntryKind.Buy, new(2026, 9, 1), 100, 500_00));
        Assert.Equal((0, 0L), (kestrel.Plan.Entries.Count, kestrel.Plan.OutByE8));
        // Without a trade they are there from the day of the price, which is what says what they are worth.
        Assert.Equal(new DateOnly(2026, 12, 23), One(100, 23, [Trade("OGB", 24, "Buy", 5)]).Plan.Before!.Date);

        static PlannedSecurity One(long units, int priced, ReportTrade[] trades, params HoldingEntryEntity[] here) =>
            Plan(new([Held("KSM", units, new DateOnly(2026, 11, 30).AddDays(priced))], trades, 0, 0, []) { HasAllHoldings = true }, Known("KSM", here)).Single(s => s.Plan.Code == "KSM");
    }

    [Fact]
    public void What_may_be_here_already_or_was_said_to_be_owned_later_needs_a_yes()
    {
        var report = new ReportFile([Held("KSM", 10, AsAt)], [Trade("KSM", 20, "Buy", 10)], 0, 0, []) { HasAllHoldings = true };
        var again = Plan(report, Known("KSM", [Entry(HoldingEntryKind.Buy, new(2026, 12, 20), 10, 499_00)])).Single();
        Assert.Equal((true, true), (again.CanComeIn, again.NeedsYes));
        // Typed after the report's day, and very likely the same units.
        var later = Plan(report, Known("KSM", [Entry(HoldingEntryKind.AlreadyOwn, new(2026, 12, 28), 10, 499_00)])).Single();
        Assert.Equal((0L, true, new DateOnly(2026, 12, 28)), (later.Plan.OutByE8, later.NeedsYes, later.Plan.OwnedLater));
        // Nothing says how many there are, so nothing was checked.
        Assert.True(Plan(report with { HasAllHoldings = false, Holdings = [] }).Single().NeedsYes);
    }

    [Fact]
    public void A_trade_typed_in_the_reports_time_that_it_does_not_have_needs_a_yes()
    {
        // 110 held: 100 from before, and 10 bought on the 10th that were typed on the 12th. The two together make up the units all the same.
        var typed = Entry(HoldingEntryKind.Buy, new(2026, 12, 12), 10, 500_00);
        var share = Only(110, typed);
        Assert.Equal((0L, true, true), (share.Plan.OutByE8, share.CanComeIn, share.NeedsYes));
        Assert.Equal(typed.Id, Assert.Single(share.Plan.NotInReport).Id);

        // Before the report's trades too, when it is within a week of one just like it.
        Assert.Single(Only(110, Entry(HoldingEntryKind.Buy, new(2026, 12, 4), 10, 500_00)).Plan.NotInReport);

        // Not another from before them, nor what another report brought, nor units that another account here got or sent.
        Assert.Empty(Only(110, Entry(HoldingEntryKind.Buy, new(2026, 12, 4), 11, 500_00)).Plan.NotInReport);
        Assert.Empty(Only(110, Entry(HoldingEntryKind.Buy, new(2026, 12, 2), 10, 500_00)).Plan.NotInReport);
        Assert.Empty(Only(110, Entry(HoldingEntryKind.Buy, new(2026, 12, 12), 10, 500_00, report: Report)).Plan.NotInReport);
        Assert.Empty(Only(110, Entry(HoldingEntryKind.TransferOut, new(2026, 12, 12), 10, 0, other: Other)).Plan.NotInReport);
        // Nothing new comes in, so there is nothing to ask.
        var same = Only(20, Entry(HoldingEntryKind.Buy, new(2026, 12, 10), 10, 500_00), typed);
        Assert.Equal((0, 0, false), (same.Plan.Entries.Count, same.Plan.NotInReport.Count, same.NeedsYes));

        // The time is the whole report's: its first trade is another security's.
        static PlannedSecurity Only(long units, params HoldingEntryEntity[] here) =>
            Plan(new([Held("KSM", units, AsAt)], [Trade("KSM", 10, "Buy", 10), Trade("OGB", 5, "Buy", 1)], 0, 0, []) { HasAllHoldings = true }, Known("KSM", here)).Single(s => s.Plan.Code == "KSM");
    }

    /// <summary>
    /// Any two histories, some of them typed by hand and now and then a few days off, and two reports of any part of each in any order, with whatever happened between them. One may have changed its code,
    /// and either may have had a split that nobody entered. Whatever needs no yes has every trade once, comes to the units there truly were and leaves the days alone that the report can't speak for.
    /// </summary>
    [Fact]
    public void Any_part_of_a_history_comes_to_what_is_held()
    {
        var random = new Random(28);
        var (came, again, asked, gone, recoded, split) = (0, 0, 0, 0, 0, 0);
        for (var round = 0; round < 4_000; round++)
        {
            // KSN is what KSM is called from some day on.
            string[] codes = ["KSM", "KSN", "OGB"];
            var changed = round % 4 == 1 ? random.Next(2, 61) : int.MaxValue;
            var splits = new Dictionary<bool, int> { [true] = round % 5 == 1 ? random.Next(2, 61) : int.MaxValue, [false] = round % 5 == 2 ? random.Next(2, 61) : int.MaxValue };
            var before = new Dictionary<bool, long> { [true] = random.Next(2) * random.Next(1, 200), [false] = random.Next(2) * random.Next(1, 200) };
            var price = random.Next(500, 5_000);
            var truth = before.Keys.ToDictionary(old => old, old => Possible(History(old), old));
            var typed = round % 3 != 0;
            var slips = new List<(ReportTrade Trade, HoldingEntryEntity Entry)>();
            var here = codes.ToDictionary(c => c, _ => new List<HoldingEntryEntity>());
            foreach (var trade in truth.Values.SelectMany(t => t).Where(_ => typed && random.Next(4) == 0))
            {
                var entry = Typed(trade);
                if (round % 3 == 2 && random.Next(3) == 0)
                {
                    entry.Date = Day(Math.Clamp(Number(trade.Date) + random.Next(1, 4) * (random.Next(2) * 2 - 1), 1, 60));
                    slips.Add((trade, entry));
                }

                here[trade.Code].Add(entry);
            }

            var ids = codes.ToDictionary(c => c, _ => Guid.NewGuid());
            var last = 0;
            DateOnly? newest = null;
            // Whether the report before left it as it truly was.
            var good = codes.ToDictionary(c => c, _ => false);
            for (var turn = 0; turn < 2; turn++)
            {
                var from = random.Next(1, 50);
                var to = random.Next(from, 61);
                var shown = truth.Values.SelectMany(t => t).Where(t => Number(t.Date) >= from && Number(t.Date) <= to).OrderBy(t => t.Date).ToList();
                // One is priced on the last day, as whatever still trades is, and the other on any day before that a split isn't after.
                var holdings = codes.Select(c => (Code: c, Units: Units(c, to))).Where(h => h.Units > 0).Select(h => Priced(h.Code, h.Units, to)).ToList();
                if (!holdings.Exists(h => h.Code == "OGB") && !shown.Exists(t => Number(t.Date) == to)) continue;
                var report = new ReportFile(holdings, ReportFile.OwnReferences(shown), 0, 0, []) { HasAllHoldings = true };
                var absent = codes.Where(c => !holdings.Exists(h => h.Code == c) && !shown.Exists(t => t.Code == c) && Counts(c, to) > 0).ToList();
                Assert.Equal(absent, ReportPlan.Missing(report, Mine, Here(), AsAt).Select(m => m.Security.Code));
                gone += absent.Count;
                var plans = ReportPlan.Of(report, Mine, Here(), NoAnswers, AsAt, newest);
                // Its last sale can be in this report.
                var held = plans.FirstOrDefault(s => s.Plan.Code == "KSM")?.Plan.UnitsE8 / Unit ?? Counts("KSM", to);
                foreach (var share in plans)
                {
                    var code = share.Plan.Code;
                    var divided = splits[code != "OGB"];
                    // Where nothing says what they cost, as many as a split would give are asked about.
                    if (!typed && turn == 0 && divided > to && changed > to) Assert.True(share is { CanComeIn: true, NeedsYes: false } || (share.Plan.Doubts is [ShareBeforeDoubt.Split] && share.Plan.Before!.CostBasis == CostBasis.NotKnown), $"round {round}: {share.Plan.OutByE8}, {share.Plan.Problem}, {string.Join(", ", share.Plan.Doubts)}: {holdings.Find(h => h.Code == code)}, {string.Join(", ", share.Plan.Entries.Select(e => $"{e.Kind} {Number(e.Date)} {e.UnitsE8 / Unit} {e.AmountCents}"))}");
                    if (share.Plan.NotInReport.Count > 0) asked++;
                    if (share.MayHaveBeen.Count > 0) recoded++;
                    if (share.Plan.Doubts.Contains(ShareBeforeDoubt.Split)) split++;
                    if (share.Plan.Before is { } made)
                    {
                        // Asked about or not, it leaves the days before alone.
                        Assert.True(Number(made.Date) >= from || made.Date > newest || (here[code].Count == 0 && !(newest < Day(to))) || shown.Count == 0, $"round {round}, turn {turn}: from before on {Number(made.Date)}, {from} to {to}");
                        Assert.True(!share.CanComeIn || share.NeedsYes || here[code].Count == 0, $"round {round}, turn {turn}: units nobody knew of");
                        Assert.True(!share.CanComeIn || share.NeedsYes || Number(made.Date) >= divided || to < divided || Units(code, divided) == 0, $"round {round}, turn {turn}: made up of a split on {divided}, {from} to {to}, {changed}: {Units(code, to)}, {string.Join(", ", share.Plan.Entries.Select(e => $"{e.Kind} {Number(e.Date)} {e.UnitsE8 / Unit}"))}");
                    }

                    // One the report doesn't have, that slipped over its last day: nothing here could tell.
                    if (slips.Exists(s => s.Trade.Code == code && Number(s.Entry.Date) > to != Number(s.Trade.Date) > to && !shown.Contains(s.Trade)))
                    {
                        good[code] = false;
                        continue;
                    }

                    // With no entry only a price comes in, whatever is held.
                    if (!share.CanComeIn || share.NeedsYes || share.Plan.Entries.Count == 0)
                    {
                        good[code] = share.Plan is { Entries.Count: 0, OutByE8: 0 };
                        continue;
                    }

                    // What a report brought under the old code isn't counted again under the new one.
                    if (code == "KSN" && here["KSM"].Exists(e => e.ShareReportId is not null)) Assert.True(held == 0 || share.Plan.Before is null, $"round {round}, turn {turn}: {held} twice");
                    // Never the same trade on two days: its row and what was typed for it.
                    Assert.False(slips.Exists(s => s.Trade.Code == code && here[code].Contains(s.Entry) && shown.Contains(s.Trade) && !shown.Exists(t => t.Code == code && Key(t) == Key(s.Entry))), $"round {round}, turn {turn}: twice");
                    // A report has all of a day's trades or none, so each kind of trade on a day is there as often as in the report or as it was here.
                    var (told, had) = (Counted(shown.Where(t => t.Code == code).Select(Key)), Counted(here[code].Where(e => e.Kind != HoldingEntryKind.AlreadyOwn).Select(Key)));
                    var expected = told.Keys.Union(had.Keys).Order().ToDictionary(k => k, k => Math.Max(told.GetValueOrDefault(k), had.GetValueOrDefault(k)));
                    foreach (var entry in share.Plan.Entries) (entry.Id, entry.ShareReportId) = (Guid.CreateVersion7(), Report);
                    here[code].AddRange(share.Plan.Entries);
                    Assert.Equal(expected, Counted(here[code].Where(e => e.Kind != HoldingEntryKind.AlreadyOwn).Select(Key)));
                    Assert.True(Units(code, to) == Sum(code, to), $"round {round}, turn {turn}: {Units(code, to)} and {Sum(code, to)}");
                    if (turn == 1 && good[code]) Assert.True(Units(code, Math.Max(last, to)) == Sum(code, Math.Max(last, to)), $"round {round}, afterwards: {Units(code, Math.Max(last, to))} and {Sum(code, Math.Max(last, to))}, {last}, {from} to {to}: {string.Join(", ", here[code].OrderBy(e => e.Date).Select(e => $"{e.Kind} {Number(e.Date)} {e.UnitsE8 / Unit}"))}");
                    good[code] = true;
                    came++;
                    again += turn;
                }

                last = to;
                newest = report.LastDay;
                foreach (var share in ReportPlan.Of(report, Mine, Here(), NoAnswers, AsAt, newest).Where(s => good[s.Plan.Code])) Assert.Empty(share.Plan.Entries);
            }

            KnownSecurity[] Here() => [.. codes.Select(c => new KnownSecurity(ids[c], c, [], here[c], [], []))];

            string CodeOn(bool old, int day) => !old ? "OGB" : day >= changed ? "KSN" : "KSM";

            // Two for one, in the morning.
            long Units(string code, int day)
            {
                var old = code != "OGB";
                if (CodeOn(old, day) != code) return 0;
                var units = before[old] * (day >= splits[old] ? 2 : 1);
                foreach (var trade in truth[old].Where(t => Number(t.Date) <= day)) units += Signed(trade) * (day >= splits[old] && Number(trade.Date) < splits[old] ? 2 : 1);
                return units;
            }

            long Sum(string code, int day) => here[code].Where(e => Number(e.Date) <= day).Sum(e => (e.Kind == HoldingEntryKind.Sell ? -e.UnitsE8 : e.UnitsE8) / Unit);

            // Those typed without the buys they sold come to none, as a book does, and not to fewer.
            long Counts(string code, int day) => here[code].Where(e => Number(e.Date) <= day).OrderBy(e => (e.Date, e.Kind == HoldingEntryKind.Sell))
                .Aggregate(0L, (sum, e) => Math.Max(0, sum + (e.Kind == HoldingEntryKind.Sell ? -e.UnitsE8 : e.UnitsE8) / Unit));

            long PriceOn(bool old, int day) => price * (long)random.Next(97, 104) / (day >= splits[old] ? 200 : 100);

            ReportHolding Priced(string code, long units, int to)
            {
                var (old, day) = (code != "OGB", to);
                if (old) day = random.Next(splits[old] <= to ? splits[old] : 1, to + 1);
                return Held(code, units, Day(day)) with { PriceMicros = PriceOn(old, day) * Dollar / 100, AverageMicros = random.Next(2) == 0 ? null : Average(old, to) };
            }

            // To a hundredth of a cent, as a broker works it out: a sale takes its part of the cost.
            long? Average(bool old, int to)
            {
                var (units, cents, isSplit) = ((decimal)before[old], (decimal)before[old] * price, false);
                foreach (var trade in truth[old].Where(t => Number(t.Date) <= to))
                {
                    if (!isSplit && Number(trade.Date) >= splits[old]) (units, isSplit) = (units * 2, true);
                    cents = Signed(trade) > 0 ? cents + trade.SettledCents!.Value : cents - cents * (trade.UnitsE8 / Unit) / units;
                    units += Signed(trade);
                }

                if (!isSplit && to >= splits[old]) units *= 2;
                return units > 0 ? (long)Math.Round(cents / units * 100) * 100 : null;
            }

            List<ReportTrade> History(bool old)
            {
                var constant = random.Next(4) == 0;
                return [.. Enumerable.Range(0, random.Next(1, 14)).Select(i => (Number: i, Day: random.Next(1, 61))).Select(d =>
                {
                    var units = random.Next(1, 6) * 10;
                    var cents = units * PriceOn(old, d.Day);
                    return Trade(CodeOn(old, d.Day), 0, random.Next(3) == 0 ? "Sell" : random.Next(5) == 0 ? "DRP" : "Buy", units) with
                    {
                        Date = Day(d.Day), SettledCents = cents, ValueCents = cents, Reference = constant ? "0" : random.Next(3) == 0 ? null : $"{old}{d.Number}",
                    };
                }).OrderBy(t => t.Date)];
            }

            // Nothing is sold that isn't there.
            List<ReportTrade> Possible(List<ReportTrade> trades, bool old)
            {
                var (units, isSplit) = (before[old], false);
                return [.. trades.Where(t =>
                {
                    if (!isSplit && Number(t.Date) >= splits[old]) (units, isSplit) = (units * 2, true);
                    if (units + Signed(t) < 0) return false;
                    units += Signed(t);
                    return true;
                })];
            }
        }

        Assert.True(came > 3_000 && again > 300 && asked > 100 && gone > 100 && recoded > 100 && split > 100,
            $"Only {came} came in, {again} of them second, {asked} were asked about, {gone} were gone, {recoded} had another code and {split} may have been split.");

        static long Signed(ReportTrade trade) => (trade.Movement == "Sell" ? -trade.UnitsE8 : trade.UnitsE8) / Unit;

        HoldingEntryEntity Typed(ReportTrade trade) => new()
        {
            Id = Guid.CreateVersion7(), AccountId = Mine, Kind = Movement.Of(trade.Movement, NoAnswers)!.Value, Date = trade.Date, UnitsE8 = trade.UnitsE8, AmountCents = trade.SettledCents!.Value - random.Next(2) * 100,
            CostBasis = CostBasis.Exact, Reference = random.Next(2) == 0 ? trade.Reference : null,
        };

        static DateOnly Day(int number) => new DateOnly(2026, 9, 1).AddDays(number);
        static int Number(DateOnly day) => day.DayNumber - new DateOnly(2026, 9, 1).DayNumber;

        static Dictionary<(HoldingEntryKind, DateOnly, long), int> Counted(IEnumerable<(HoldingEntryKind, DateOnly, long)> keys) => keys.GroupBy(k => k).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        static (HoldingEntryKind, DateOnly, long) Key(object of) => of is ReportTrade t ? (Movement.Of(t.Movement, NoAnswers)!.Value, t.Date, t.UnitsE8) : of is HoldingEntryEntity e ? (e.Kind, e.Date, e.UnitsE8) : default;
    }

    [Fact]
    public void Holdings_without_trades_come_into_an_empty_account_without_a_question()
    {
        var report = new ReportFile([Held("KSM", 150, AsAt), Held("OGB", 200, AsAt), Held("WBI", 80, AsAt.AddDays(-200))], [], 0, 0, []) { HasAllHoldings = true };
        Assert.All(Plan(report), s => Assert.Equal((true, false, 0L, CostBasis.Estimate), (s.CanComeIn, s.NeedsYes, s.Plan.OutByE8, Assert.Single(s.Plan.Entries).CostBasis)));
    }

    [Fact]
    public void What_is_held_here_and_not_in_the_report_is_listed()
    {
        var day = new DateOnly(2026, 6, 30);
        KnownSecurity[] here =
        [
            Known("OLD", [Entry(HoldingEntryKind.Buy, day, 100, 1_000_00, report: Report)]), Known("GUM", [Entry(HoldingEntryKind.Buy, day, 40, 1_000_00)]), Known("KSM", [Entry(HoldingEntryKind.Buy, day, 5, 50_00)]),
            // Sold before, of another account, and bought after the report's day.
            Known("SLD", [Entry(HoldingEntryKind.Buy, day, 5, 50_00), Entry(HoldingEntryKind.Sell, day.AddDays(1), 5, 50_00)]), Known("OTH", [Entry(HoldingEntryKind.Buy, day, 5, 50_00, Other)]),
            Known("LAT", [Entry(HoldingEntryKind.Buy, AsAt.AddDays(1), 5, 50_00)]),
        ];
        var report = new ReportFile([Held("KSM", 5, AsAt)], [], 0, 0, []) { HasAllHoldings = true };
        Assert.Equal([("GUM", 40 * Unit, false), ("OLD", 100 * Unit, true)], ReportPlan.Missing(report, Mine, here, AsAt).Select(m => (m.Security.Code, m.UnitsE8, m.FromReport)));
        Assert.Empty(ReportPlan.Missing(report with { HasAllHoldings = false }, Mine, here, AsAt));
    }

    [Fact]
    public void A_new_code_is_not_ticked_while_a_holding_it_may_have_been_is_missing()
    {
        var day = new DateOnly(2026, 6, 30);
        Assert.Equal(["OLD"], New(100, Known("OLD", [Entry(HoldingEntryKind.Buy, day, 100, 1_000_00)])).MayHaveBeen);
        Assert.True(New(100, Known("OLD", [Entry(HoldingEntryKind.Buy, day, 100, 1_000_00)])).NeedsYes);
        // Bought more of since, so it isn't as many. What an earlier report had and this one doesn't is reason enough; what was typed may be with another broker.
        Assert.Equal(["OLD"], New(120, Known("OLD", [Entry(HoldingEntryKind.Buy, day, 100, 1_000_00, report: Report)])).MayHaveBeen);
        Assert.False(New(120, Known("OLD", [Entry(HoldingEntryKind.Buy, day, 100, 1_000_00)])).NeedsYes);
        // The report has its trades by the old code.
        var both = new ReportFile([Held("NEW", 100, AsAt)], [Trade("OLD", 4, "Buy", 100)], 0, 0, []) { HasAllHoldings = true };
        Assert.Equal(["OLD"], Plan(both).Single(s => s.Plan.Code == "NEW").MayHaveBeen);
        // Once the code is changed here it is the same one.
        Assert.False(New(100, Known("NEW", [Entry(HoldingEntryKind.Buy, day, 100, 1_000_00)], null, "OLD")).NeedsYes);

        static PlannedSecurity New(long units, KnownSecurity here) => Plan(new([Held("NEW", units, AsAt)], [], 0, 0, []) { HasAllHoldings = true }, here).Single();
    }

    [Fact]
    public void Units_missing_since_the_last_report_come_after_it_and_need_a_yes()
    {
        // 100 to June. 50 more were bought in August, which neither report has.
        var here = Known("KSM", [Entry(HoldingEntryKind.AlreadyOwn, new(2024, 1, 10), 100, 1_000_00, report: Report)]);
        var june = new DateOnly(2026, 6, 30);
        var share = One([Trade("KSM", 5, "Buy", 10)], 160);
        Assert.Equal((new DateOnly(2026, 12, 5), 50 * Unit, true), (share.Plan.Before!.Date, share.Plan.Before.UnitsE8, share.NeedsYes));
        Assert.Equal([ShareBeforeDoubt.EntriesHere], share.Plan.Doubts);
        // 1,600 in all, less the 1,000 here and the 100 of the trade.
        Assert.Equal(500_00, share.Plan.Before.AmountCents);
        // Another security's trade says from when the report has them all.
        Assert.Equal(new DateOnly(2026, 12, 2), One([Trade("OGB", 2, "Buy", 1)], 150).Plan.Before!.Date);
        // Nothing traded: on the day of the price, or after the last report when that is later.
        Assert.Equal(AsAt, One([], 150).Plan.Before!.Date);
        Assert.Equal(june.AddDays(1), One([Trade("OGB", -300, "Buy", 1)], 150).Plan.Before!.Date);

        PlannedSecurity One(ReportTrade[] trades, long units) =>
            ReportPlan.Of(new([Held("KSM", units, AsAt)], [.. trades.Select(t => t with { SettledCents = 100_00 })], 0, 0, []) { HasAllHoldings = true }, Mine, [here], NoAnswers, AsAt, june).Single(s => s.Plan.Code == "KSM");
    }

    [Fact]
    public void Units_already_owned_are_asked_about_when_a_row_of_it_did_not_come_in()
    {
        var report = new ReportFile([Held("KSM", 110, AsAt), Held("OGB", 110, AsAt)], [Trade("KSM", 4, "Buy", 10), Trade("OGB", 4, "Buy", 10)], 0, 0, []) { HasAllHoldings = true };
        report = report with { Trades = [.. report.Trades.Select(t => t with { SettledCents = 120_00 })] };
        Assert.All(Plan(report), s => Assert.False(s.NeedsYes));
        Assert.Equal([true, false], Plan(report with { CodesNotAllRead = new HashSet<string> { "KSM" } }).Select(s => s.Plan.Doubts.Contains(ShareBeforeDoubt.NotAllRead) && s.NeedsYes));
        // Dated after today, so it isn't read.
        Assert.Equal(["OGB"], (report with { Trades = [.. report.Trades, Trade("OGB", 40, "Buy", 5)] }).UpTo(AsAt).CodesNotAllRead);
    }

    [Theory]
    [InlineData("--", "", false)] // so the broker writes them with one
    [InlineData("-", "1", true)] // nothing to compare it with
    [InlineData("+", "", false)]
    [InlineData("++-", "3", false)] // the usual one that takes another back
    [InlineData("+-", "2", false)]
    [InlineData("--+", "1,2,3", true)]
    public void A_reports_own_rows_show_what_a_buy_with_a_minus_is(string signs, string reversed, bool isUnclear)
    {
        // The second is another kind that adds units, and they are written alike.
        var report = new ReportFile([Held("KSM", 40, AsAt)], [.. signs.Select((c, i) => Trade("KSM", 3 + i, i == 1 ? "In" : "Buy", 10) with { IsMinus = c == '-', Row = i + 1, SettledCents = 120_00 })], 0, 0, []);
        var share = Assert.Single(ReportPlan.Of(report, Mine, [], new Dictionary<string, HoldingEntryKind>(StringComparer.OrdinalIgnoreCase) { ["In"] = HoldingEntryKind.TransferIn }, AsAt));

        Assert.Equal((reversed, isUnclear), (string.Join(',', share.Plan.Reversed), share.Plan.IsSignUnclear));
        Assert.Equal(signs.Length - share.Plan.Reversed.Count, share.Plan.Entries.Count(e => e.Kind != HoldingEntryKind.AlreadyOwn));
    }

    [Fact]
    public void Only_the_sales_with_the_less_common_sign_are_asked_about()
    {
        ReportTrade[] trades =
        [
            Trade("KSM", 3, "Buy", 40), Trade("KSM", 4, "Sell", 10) with { IsMinus = true, Row = 4 }, Trade("KSM", 5, "Sell", 10) with { Row = 5 }, Trade("OGB", 4, "Sell", 10) with { IsMinus = true, Row = 6 },
            // Not a sale, and a sign of its own.
            Trade("WBI", 4, "Exit", 10) with { Row = 7 },
        ];
        var shares = Signed(trades);
        Assert.Equal([5], shares["KSM"].Plan.Reversed);
        Assert.Equal((true, false, 2), (shares["KSM"].NeedsYes, shares["KSM"].Plan.IsSignUnclear, shares["KSM"].Plan.Entries.Count));
        Assert.Equal((0, false), (shares["OGB"].Plan.Reversed.Count, shares["OGB"].NeedsYes));
        Assert.Equal((0, false), (shares["WBI"].Plan.Reversed.Count, shares["WBI"].NeedsYes));
        // The other way round.
        shares = Signed([.. trades.Select(t => t with { IsMinus = t.Movement == "Sell" && !t.IsMinus })]);
        Assert.Equal([5], shares["KSM"].Plan.Reversed);

        // As many of each, so it is anyone's guess, but only where there are any.
        shares = Signed([.. trades[..3], trades[4]]);
        Assert.Equal([4, 5], shares["KSM"].Plan.Reversed);
        Assert.True(shares["KSM"].Plan.IsSignUnclear);
        Assert.Equal((0, false), (shares["WBI"].Plan.Reversed.Count, shares["WBI"].NeedsYes));
        Assert.All(Signed([.. trades.Select(t => t with { IsMinus = t.Movement == "Sell" })]).Values, s => Assert.Empty(s.Plan.Reversed));

        static Dictionary<string, PlannedSecurity> Signed(ReportTrade[] trades) => ReportPlan.Of(new ReportFile([Held("KSM", 30, AsAt), Held("OGB", 30, AsAt), Held("WBI", 30, AsAt)], [.. trades.Select(t => t with { SettledCents = t.UnitsE8 / Unit * 12_00 })], 0, 0, []) { HasAllHoldings = true }, Mine, [],
            new Dictionary<string, HoldingEntryKind>(StringComparer.OrdinalIgnoreCase) { ["Exit"] = HoldingEntryKind.TransferOut }, AsAt).ToDictionary(s => s.Plan.Code);
    }

    [Fact]
    public void An_average_of_two_rows_is_as_rounded_as_both()
    {
        // 10 bought, two for one, and 9,980 more, half of it with each of two accounts of the broker's: $50 of rounding in all.
        var report = new ReportFile([Row(5_000), Row(5_000)], [Trade("KSM", 4, "Buy", 10) with { SettledCents = 10_00 }, Trade("KSM", 9, "Buy", 9_980) with { SettledCents = 9_980_00 }], 0, 0, []) { HasAllHoldings = true };
        Assert.Contains(ShareBeforeDoubt.Split, Plan(report).Single().Plan.Doubts);
        Assert.Equal(25_01, Row(5_000).RoundingCents);

        static ReportHolding Row(long units) => Held("KSM", units, AsAt) with { PriceMicros = 1_020_000, AverageMicros = Dollar };
    }

    [Fact]
    public void An_older_trade_that_comes_in_as_well_takes_the_units_to_its_day()
    {
        // Typed only from March on, and the report to June brought in. A sale of 20 on 1 March isn't here.
        var here = Known("KSM", [Entry(HoldingEntryKind.Buy, new(2026, 2, 1), 10, 100_00), Entry(HoldingEntryKind.Buy, new(2026, 7, 1), 10, 100_00)]);
        ReportTrade sale = Trade("KSM", 0, "Sell", 20) with { Date = new(2026, 3, 1) };
        var share = ReportPlan.Of(new ReportFile([Held("KSM", 10, AsAt)], [sale], 0, 0, []) { HasAllHoldings = true }, Mine, [here], NoAnswers, AsAt, new DateOnly(2026, 6, 30)).Single();
        Assert.Equal((sale.Date, null, true), (share.Plan.Before!.Date, share.Plan.Problem, share.NeedsYes));
    }

    [Fact]
    public void A_far_price_can_be_taken_only_where_nothing_else_is_in_the_way()
    {
        Assert.True(Bank(200).CanTakeFarPrice);
        // With an entry to come as well.
        Assert.Equal((true, true), (Bank(150).CanTakeFarPrice, Bank(150).CanComeIn));
        Assert.DoesNotContain(Plan(Sample), s => s.CanTakeFarPrice);
        var asked = Known("KSM", [Entry(HoldingEntryKind.Buy, new(2025, 1, 1), 5, 500_00)]);
        var report = new ReportFile([Held("KSM", 5, AsAt)], [Trade("KSM", 4, "Exit", 1)], 0, 0, []) { HasAllHoldings = true };
        Assert.Equal((false, 12 * Dollar), (Plan(report, asked).Single().CanTakeFarPrice, Plan(report, asked).Single().FarPrice!.Micros));

        static PlannedSecurity Bank(long units) => Plan(Sample, Known("OGB", [Entry(HoldingEntryKind.AlreadyOwn, new(2026, 12, 1), units, 2_000_00)], [Price(new(2026, 12, 1), 10)])).Single(s => s.Plan.Code == "OGB");
    }

    [Fact]
    public void A_later_sale_that_needs_its_units_stops_it()
    {
        var removal = Remove([Entry(HoldingEntryKind.Buy, new(2026, 11, 2), 10, 100_00, report: Report), Entry(HoldingEntryKind.Sell, AsAt, 4, 50_00)], []);
        Assert.Equal(BookProblem.TooFewUnits, removal.Problem);
    }

    [Fact]
    public void A_price_that_something_else_rests_on_stays()
    {
        var day = new DateOnly(2026, 11, 2);
        // What they cost isn't known, so nothing else says what they are worth.
        var typed = Entry(HoldingEntryKind.AlreadyOwn, day, 10, 0);
        typed.CostBasis = CostBasis.NotKnown;
        var removal = Remove([typed], [Price(day.AddDays(-1), 11, Report)]);
        Assert.Equal((0, null), (removal.Prices.Count, removal.Problem));
    }
}
