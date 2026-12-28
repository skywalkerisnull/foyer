using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Holdings.Reports;

/// <summary>A security that is here, with everything a plan needs of it.</summary>
/// <param name="PastCodes">Codes it had before, by which an older report has it.</param>
/// <param name="Entries">Of every account.</param>
internal sealed record KnownSecurity(
    Guid Id, string Code, IReadOnlyCollection<string> PastCodes, IReadOnlyList<HoldingEntryEntity> Entries, IReadOnlyList<SecuritySplitEntity> Splits, IReadOnlyList<SecurityPriceEntity> Prices);

/// <summary>A security held in the account on the report's day that its sheet of holdings doesn't have.</summary>
/// <param name="FromReport">Whether a report has had it, this one's trades included. What was only ever typed may be with another broker.</param>
internal sealed record MissingHolding(KnownSecurity Security, long UnitsE8, bool FromReport);

/// <summary>What a report would do to one security, held up against every account that has it.</summary>
/// <param name="Id">The security, when it is here already.</param>
/// <param name="Prices">The prices that would be recorded: for days without one, and not far from the last.</param>
/// <param name="FarPrice">One that isn't, because it is more than double the last price here or less than half of it.</param>
internal sealed record PlannedSecurity(Guid? Id, SecurityPlan Plan, IReadOnlyList<PricePoint> Prices, PricePoint? FarPrice)
{
    /// <summary>The entries of other reports that this one has too, or that are part of the units it has.</summary>
    public IReadOnlyList<Guid> RestsOn { get; init; } = [];
    /// <summary>The days of other reports' prices that this one has too.</summary>
    public IReadOnlyList<DateOnly> SamePrices { get; init; } = [];
    /// <summary>
    /// Codes that the units may have had: it isn't here yet, comes with units that no trade explains, and these are held here and not in the report. To bring it in
    /// and leave them would count the units twice.
    /// </summary>
    public IReadOnlyList<string> MayHaveBeen { get; init; } = [];
    /// <summary>Whether <see cref="FarPrice"/> can be recorded all the same when a person says it is right.</summary>
    public bool CanTakeFarPrice { get; init; }

    public bool HasNew => Plan.Entries.Count + Prices.Count > 0;

    public bool CanComeIn => HasNew && Plan.Problem is null && Plan.Unknown.Count == 0;

    /// <summary>It can come in, but not to what the report has as far as that can be told, or not all of it, or some may be here already: only when a person says so.</summary>
    public bool NeedsYes => CanComeIn && Plan.Entries.Count > 0 && (Plan.Doubts.Count > 0 || MayHaveBeen.Count > 0 || Plan.Reversed.Count > 0 || Plan.OutByE8 != 0 || Plan.ReportUnitsE8 is null || Plan.NoAmount.Count > 0 || Plan.Repeats.Count > 0 || Plan.OwnedLater is not null || Plan.ChangesNewer || Plan.NotInReport.Count > 0);
}

/// <summary>The plan of a whole report for one account. Changes nothing, and asks for nothing: the caller has read it all.</summary>
internal static class ReportPlan
{
    /// <summary>Which of the household's securities a code on the ASX is: the one that has it, or else the only one that had it.</summary>
    public static T? Find<T>(string code, IReadOnlyCollection<T> here, Func<T, string> codeOf, Func<T, IEnumerable<string>> pastOf) where T : class
    {
        if (here.FirstOrDefault(s => Same(codeOf(s))) is { } now) return now;
        var had = here.Where(s => pastOf(s).Any(Same)).Take(2).ToList();
        return had.Count == 1 ? had[0] : null;

        bool Same(string other) => string.Equals(other, code, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Each security of the report, by code.</summary>
    /// <param name="here">The household's securities on the ASX.</param>
    /// <param name="reportDay">The day the holdings are of, for when nothing in the report has a date.</param>
    /// <param name="newest">The last day of the newest report brought into this account; null without one.</param>
    public static IReadOnlyList<PlannedSecurity> Of(ReportFile report, Guid accountId, IReadOnlyCollection<KnownSecurity> here, IReadOnlyDictionary<string, HoldingEntryKind> answers, DateOnly reportDay, DateOnly? newest = null)
    {
        var asAt = report.LastDay ?? reportDay;
        var firstTrade = report.Trades.Select(t => (DateOnly?)t.Date).Min();
        // One that changed its code can be in the report by both.
        var codes = report.Holdings.Select(h => h.Code).Concat(report.Trades.Select(t => t.Code)).Distinct(StringComparer.Ordinal)
            .ToDictionary(c => c, c => Find(c, here, s => s.Code, s => s.PastCodes), StringComparer.Ordinal);
        string NameOf(string code) => codes[code]?.Code ?? code;
        var held = report.Holdings.ToLookup(h => NameOf(h.Code), StringComparer.Ordinal);
        var trades = report.Trades.ToLookup(t => NameOf(t.Code), StringComparer.Ordinal);
        var odd = OddSigns([.. report.Trades.Select(t => (Kind: Movement.Of(t.Movement, answers) ?? HoldingEntryKind.Unspecified, t.IsMinus)).Where(t => t.Kind != HoldingEntryKind.Unspecified)]);
        List<PlannedSecurity> shares = [.. codes.Select(c => (Code: NameOf(c.Key), Known: c.Value)).DistinctBy(c => c.Code).OrderBy(c => c.Code, StringComparer.Ordinal)
            .Select(c => One(c.Code, c.Known, [.. held[c.Code]], [.. trades[c.Code]]))];

        // Held here and not in the report: those it doesn't name, and those of which it has only trades.
        List<(string Code, long UnitsE8, bool FromReport)> missing = [.. Missing(report, accountId, here, reportDay).Select(m => (m.Security.Code, m.UnitsE8, m.FromReport)),
            .. shares.Where(s => s.Plan is { ReportUnitsE8: 0, UnitsE8: > 0 }).Select(s => (s.Plan.Code, s.Plan.UnitsE8, true))];
        return [.. shares.Select(s => s with { MayHaveBeen = MayHaveBeen(s) })];

        IReadOnlyList<string> MayHaveBeen(PlannedSecurity share)
        {
            if (missing.Count == 0 || codes.Values.FirstOrDefault(k => k?.Id == share.Id && share.Id is not null) is { } known && known.Entries.SelectMany(e => In(e, accountId)).Any()) return [];
            var arrived = share.Plan.Entries.Where(e => e.Kind is HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn).Select(e => e.UnitsE8).ToHashSet();
            return [.. missing.Where(m => m.Code != share.Plan.Code && (arrived.Contains(m.UnitsE8) || (m.FromReport && share.Plan.Before is not null))).Select(m => m.Code).Order(StringComparer.Ordinal)];
        }

        PlannedSecurity One(string code, KnownSecurity? known, IReadOnlyList<ReportHolding> rows, IReadOnlyList<ReportTrade> traded)
        {
            try
            {
                var plan = ReportPlanner.Plan(code, Together(rows), report.HasAllHoldings, traded, answers, [.. (known?.Entries ?? []).SelectMany(e => In(e, accountId))], known?.Splits ?? [], known?.Prices ?? [], asAt, newest, firstTrade,
                    (known?.Entries ?? []).Where(e => e.AccountId == accountId && e.ShareReportId is null && e.OtherAccountId is null).Select(e => e.Id).ToHashSet(),
                    rows.Select(r => r.Code).Concat(traded.Select(t => t.Code)).Any(report.CodesNotAllRead.Contains), odd);
                foreach (var entry in plan.Entries) entry.AccountId = accountId;
                var counted = (known?.Entries ?? []).Where(e => e.AccountId == accountId && e.ShareReportId is not null);
                // When it ends at what the report has, all that makes that up is what the report says is held. Otherwise only the rows it has itself are its own.
                var agrees = plan is { ReportUnitsE8: not null, OutByE8: 0 };
                return Priced(known, plan) with
                {
                    RestsOn = [.. counted.Where(e => agrees ? e.Date <= asAt : plan.Here.Contains(e.Id)).Select(e => e.Id)],
                    SamePrices = [.. (known?.Prices ?? []).Where(p => p.ShareReportId is not null && plan.Prices.Any(q => q.Date == p.Date && q.Micros == p.PriceMicros)).Select(p => p.Date)],
                };
            }
            catch (OverflowException)
            {
                return new(known?.Id, new(code, rows.Count > 0 ? rows[0].Name : traded[0].Name, [], null, [], 0, [], [], null, 0, [], BookProblem.TooLarge), [], null);
            }
        }
    }

    /// <summary>
    /// Which sign is the odd one, by kind: true for a minus, false for none, null when nobody can tell. The report's own rows show how the broker writes them.
    /// </summary>
    private static Dictionary<HoldingEntryKind, bool?> OddSigns(IReadOnlyList<(HoldingEntryKind Kind, bool IsMinus)> trades)
    {
        // Sales have a minus or don't, so the sign that fewer rows have is the odd one. With as many of each, either may be.
        var odd = trades.Where(t => ReportPlanner.TakesUnits(t.Kind)).GroupBy(t => t.Kind, t => t.IsMinus).Select(g => (g.Key, Minus: g.Count(m => m), Plain: g.Count(m => !m)))
            .Where(k => k is { Minus: > 0, Plain: > 0 }).ToDictionary(k => k.Key, k => k.Minus == k.Plain ? (bool?)null : k.Minus < k.Plain);
        // What adds units has no minus as a rule, whatever its kind. Only where several rows all have one is that how they are written; one alone, or a few without it, leave it open.
        var adding = trades.Where(t => !ReportPlanner.TakesUnits(t.Kind)).ToList();
        var (minus, plain) = (adding.Count(t => t.IsMinus), adding.Count(t => !t.IsMinus));
        bool? those = plain == 0 && minus > 1 ? false : minus > plain ? null : true;
        foreach (var kind in adding.Select(t => t.Kind).Distinct()) odd[kind] = those;
        return odd;
    }

    /// <summary>
    /// Every security on the ASX that the account holds on the report's day and the report doesn't name at all, by code. None when the report doesn't say all that is held.
    /// </summary>
    public static IReadOnlyList<MissingHolding> Missing(ReportFile report, Guid accountId, IReadOnlyCollection<KnownSecurity> here, DateOnly reportDay)
    {
        if (!report.HasAllHoldings) return [];
        var asAt = report.LastDay ?? reportDay;
        var named = report.Holdings.Select(h => h.Code).Concat(report.Trades.Select(t => t.Code)).Distinct(StringComparer.Ordinal).Select(c => Find(c, here, s => s.Code, s => s.PastCodes)?.Id).ToHashSet();
        return [.. here.Where(s => !named.Contains(s.Id)).Select(s => new MissingHolding(s, UnitsOn(s), s.Entries.Any(e => e.AccountId == accountId && e.ShareReportId is not null)))
            .Where(m => m.UnitsE8 > 0).OrderBy(m => m.Security.Code, StringComparer.Ordinal)];

        long UnitsOn(KnownSecurity security)
        {
            List<HoldingEntryEntity> its = [.. security.Entries.SelectMany(e => In(e, accountId))];
            return its.Count == 0 ? 0 : new SecurityBook(its, security.Splits, []).Lines.Values.Sum(l => l.UnitsOn(asAt));
        }
    }

    /// <summary>Settles which prices are recorded, and looks at the whole of it once more, with the other accounts that hold the security.</summary>
    private static PlannedSecurity Priced(KnownSecurity? known, SecurityPlan plan)
    {
        IReadOnlyList<HoldingEntryEntity> entries = known?.Entries ?? [];
        var (prices, splits) = (known?.Prices ?? [], known?.Splits ?? []);
        // What isn't held, never was and doesn't come in needs no price.
        var wanted = entries.Count + plan.Entries.Count == 0 ? [] : plan.Prices.Where(p => !prices.Any(q => q.Date == p.Date)).ToList();
        var book = new SecurityBook(entries, splits, prices);
        // Each by itself: what a dividend was reinvested at years ago says nothing of what a unit is worth now.
        var far = wanted.FindAll(p => book.Compare([(p.Date, p.Micros, false)])[p.Date].IsFar);
        wanted.RemoveAll(far.Contains);
        if (plan.Problem is null && plan.Entries.Count + wanted.Count > 0)
        {
            var problem = BookCheck.Of([.. entries, .. plan.Entries], splits, [.. prices, .. wanted.Select(p => new SecurityPriceEntity { Date = p.Date, PriceMicros = p.Micros, Source = p.Source })]);
            if (problem is not null) plan = plan with { Problem = problem };
        }

        var share = new PlannedSecurity(known?.Id, plan, wanted, far.Count == 0 ? null : far[0]);
        return share with
        {
            CanTakeFarPrice = share.FarPrice is { } it && plan.Problem is null && plan.Unknown.Count == 0
                && BookCheck.Of([.. entries, .. plan.Entries], splits, [.. prices, .. wanted.Append(it).Select(p => new SecurityPriceEntity { Date = p.Date, PriceMicros = p.Micros, Source = p.Source })]) is null,
        };
    }

    /// <summary>
    /// An entry as one account sees it, with nothing of any other: what another account sent it came in, and what it sent went out. Without an account, as the
    /// planner has them.
    /// </summary>
    private static IEnumerable<HoldingEntryEntity> In(HoldingEntryEntity entry, Guid accountId)
    {
        if (entry.AccountId == accountId)
        {
            yield return new()
            {
                Id = entry.Id, Kind = entry.Kind, Date = entry.Date, UnitsE8 = entry.UnitsE8, AmountCents = entry.AmountCents, BrokerageCents = entry.BrokerageCents, CostBasis = entry.CostBasis,
                Reference = entry.Reference,
            };
        }
        else if (entry.OtherAccountId == accountId)
        {
            yield return new() { Id = entry.Id, Kind = HoldingEntryKind.TransferIn, Date = entry.Date, UnitsE8 = entry.UnitsE8, CostBasis = CostBasis.NotKnown };
        }
    }

    /// <summary>The rows of one security, which has one for each of the broker's accounts, as one. What a unit cost is known only when every row says it.</summary>
    private static ReportHolding? Together(IReadOnlyList<ReportHolding> rows)
    {
        if (rows.Count < 2) return rows.Count == 0 ? null : rows[0];
        var units = rows.Aggregate(0L, (sum, r) => checked(sum + r.UnitsE8));
        long? average = units > 0 && rows.All(r => r.AverageMicros is not null) ? Whole.Price(rows.Aggregate(0L, (sum, r) => checked(sum + Whole.Worth(r.UnitsE8, r.AverageMicros!.Value))), units) : null;
        var priced = rows.Where(r => r.PriceMicros is not null).MaxBy(r => r.PricedOn);
        return rows[0] with { UnitsE8 = units, AverageMicros = average is > 0 ? average : null, PriceMicros = priced?.PriceMicros, PricedOn = priced?.PricedOn, RoundingCents = rows.Sum(r => r.RoundingCents) };
    }
}

/// <summary>What taking a report out does to one security. What another report rests on isn't touched, and is that report's from then on.</summary>
/// <param name="Entries">What goes.</param>
/// <param name="Prices">Those that go: not one for a day on which units are still held in any account, and none when a day that units are held on would be left without one.</param>
/// <param name="Problem">Why it can't be done; null when it can.</param>
internal sealed record ReportRemoval(IReadOnlyList<HoldingEntryEntity> Entries, IReadOnlyList<SecurityPriceEntity> Prices, BookProblem? Problem)
{
    /// <param name="shared">The entries that another report rests on.</param>
    /// <param name="sharedPrices">The days of the prices that another report has too.</param>
    public static ReportRemoval Of(Guid reportId, IReadOnlyList<HoldingEntryEntity> entries, IReadOnlyList<SecuritySplitEntity> splits, IReadOnlyList<SecurityPriceEntity> prices, IReadOnlySet<Guid> shared, IReadOnlySet<DateOnly> sharedPrices)
    {
        List<HoldingEntryEntity> going = [.. entries.Where(e => e.ShareReportId == reportId && !shared.Contains(e.Id))], left = [.. entries.Except(going)];
        var held = Book(left, splits, prices);
        List<SecurityPriceEntity> priced = [.. prices.Where(p => p.ShareReportId == reportId && !sharedPrices.Contains(p.Date) && held?.Lines.Values.Any(l => l.UnitsOn(p.Date) > 0) != true)];
        var problem = BookCheck.Of(left, splits, [.. prices.Except(priced)]);
        // Something else rests on one of its prices.
        return problem == BookProblem.NoPrice ? new(going, [], BookCheck.Of(left, splits, prices)) : new(going, priced, problem);
    }

    /// <summary>Null when it comes to more than can be kept, which the check then says.</summary>
    private static SecurityBook? Book(IReadOnlyList<HoldingEntryEntity> entries, IReadOnlyList<SecuritySplitEntity> splits, IReadOnlyList<SecurityPriceEntity> prices)
    {
        try
        {
            return new(entries, splits, prices);
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}

internal static class BookCheck
{
    /// <summary>What is wrong with a security's records; null when nothing is.</summary>
    public static BookProblem? Of(IReadOnlyList<HoldingEntryEntity> entries, IReadOnlyList<SecuritySplitEntity> splits, IReadOnlyList<SecurityPriceEntity> prices)
    {
        try
        {
            return new SecurityBook(entries, splits, prices).Check()?.What;
        }
        catch (OverflowException)
        {
            return BookProblem.TooLarge;
        }
    }
}
