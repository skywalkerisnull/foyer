using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Holdings.Reports;

/// <summary>A security that is here, with everything a plan needs of it.</summary>
/// <param name="PastCodes">Codes it had before, by which an older report has it.</param>
/// <param name="Entries">Of every account.</param>
internal sealed record KnownSecurity(
    Guid Id, string Code, IReadOnlyCollection<string> PastCodes, IReadOnlyList<HoldingEntryEntity> Entries, IReadOnlyList<SecuritySplitEntity> Splits, IReadOnlyList<SecurityPriceEntity> Prices);

/// <summary>What a report would do to one security, held up against every account that has it.</summary>
/// <param name="Id">The security, when it is here already.</param>
/// <param name="Prices">The prices that would be recorded: for days without one, and not far from the last.</param>
/// <param name="FarPrice">One that isn't, because it is more than double the last price here or less than half of it.</param>
internal sealed record PlannedSecurity(Guid? Id, SecurityPlan Plan, IReadOnlyList<PricePoint> Prices, PricePoint? FarPrice)
{
    public bool HasNew => Plan.Entries.Count + Prices.Count > 0;

    public bool CanComeIn => HasNew && Plan.Problem is null && Plan.Unknown.Count == 0;

    /// <summary>It can come in, but not to what the report has, or not all of it: only when a person says so.</summary>
    public bool NeedsYes => CanComeIn && Plan.Entries.Count > 0 && (Plan.OutByE8 != 0 || Plan.NoAmount.Count > 0);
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
    /// <param name="reportDay">The day the holdings are of, for when the report doesn't say.</param>
    public static IReadOnlyList<PlannedSecurity> Of(ReportFile report, Guid accountId, IReadOnlyCollection<KnownSecurity> here, IReadOnlyDictionary<string, HoldingEntryKind> answers, DateOnly reportDay)
    {
        // One that changed its code can be in the report by both.
        var codes = report.Holdings.Select(h => h.Code).Concat(report.Trades.Select(t => t.Code)).Distinct(StringComparer.Ordinal)
            .ToDictionary(c => c, c => Find(c, here, s => s.Code, s => s.PastCodes), StringComparer.Ordinal);
        string NameOf(string code) => codes[code]?.Code ?? code;
        var held = report.Holdings.ToLookup(h => NameOf(h.Code), StringComparer.Ordinal);
        var trades = report.Trades.ToLookup(t => NameOf(t.Code), StringComparer.Ordinal);
        return [.. codes.Select(c => (Code: NameOf(c.Key), Known: c.Value)).DistinctBy(c => c.Code).OrderBy(c => c.Code, StringComparer.Ordinal)
            .Select(c => One(c.Code, c.Known, [.. held[c.Code]], [.. trades[c.Code]]))];

        PlannedSecurity One(string code, KnownSecurity? known, IReadOnlyList<ReportHolding> rows, IReadOnlyList<ReportTrade> traded)
        {
            try
            {
                var plan = ReportPlanner.Plan(code, Together(rows), report.HasAllHoldings, traded, answers, [.. (known?.Entries ?? []).SelectMany(e => In(e, accountId))], known?.Splits ?? [], known?.Prices ?? [], reportDay);
                foreach (var entry in plan.Entries) entry.AccountId = accountId;
                return Priced(known, plan);
            }
            catch (OverflowException)
            {
                return new(known?.Id, new(code, rows.Count > 0 ? rows[0].Name : traded[0].Name, [], null, 0, 0, [], [], null, 0, [], BookProblem.TooLarge), [], null);
            }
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

        return new(known?.Id, plan, wanted, far.Count == 0 ? null : far[0]);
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
        return rows[0] with { UnitsE8 = units, AverageMicros = average is > 0 ? average : null, PriceMicros = priced?.PriceMicros, PricedOn = priced?.PricedOn };
    }
}

/// <summary>What taking a report out does to one security.</summary>
/// <param name="Entries">What goes.</param>
/// <param name="Prices">Those that go. None, when a day that units are held on would be left without one.</param>
/// <param name="Problem">Why it can't be done; null when it can.</param>
internal sealed record ReportRemoval(IReadOnlyList<HoldingEntryEntity> Entries, IReadOnlyList<SecurityPriceEntity> Prices, BookProblem? Problem)
{
    public static ReportRemoval Of(Guid reportId, IReadOnlyList<HoldingEntryEntity> entries, IReadOnlyList<SecuritySplitEntity> splits, IReadOnlyList<SecurityPriceEntity> prices)
    {
        List<HoldingEntryEntity> going = [.. entries.Where(e => e.ShareReportId == reportId)], left = [.. entries.Where(e => e.ShareReportId != reportId)];
        List<SecurityPriceEntity> priced = [.. prices.Where(p => p.ShareReportId == reportId)];
        var problem = BookCheck.Of(left, splits, [.. prices.Except(priced)]);
        // Something else rests on one of its prices.
        return problem == BookProblem.NoPrice ? new(going, [], BookCheck.Of(left, splits, prices)) : new(going, priced, problem);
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
