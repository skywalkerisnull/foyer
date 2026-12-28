using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>What <see cref="TransferRoutes"/> makes certain now: pairs to link, and sides to mark whose other side isn't here.</summary>
internal sealed record LearntPlan(IReadOnlyList<LearntPair> Pairs, IReadOnlyList<LearntSide> OneSided)
{
    public static LearntPlan Nothing { get; } = new([], []);
    public bool IsEmpty => Pairs.Count + OneSided.Count == 0;
}

/// <summary>Reads what is needed to say which transfers are certain from those people confirmed. Changes nothing.</summary>
internal static class LearntTransfers
{
    /// <summary>Where words have gone, by what people linked, marked and undid.</summary>
    public static async Task<TransferRoutes> RoutesAsync(ProsperaDbContext db, CancellationToken ct)
    {
        var routes = new TransferRoutes();
        var linked = await (from t in db.Transactions
                            where t.TransferId != null
                            join o in db.Transactions on t.TransferId equals o.TransferId
                            where o.Id != t.Id && (t.LinkedBy == LinkSource.None || t.LinkedBy == LinkSource.Person || o.LinkedBy == LinkSource.None || o.LinkedBy == LinkSource.Person)
                            group t.Date by new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText, Other = o.AccountId } into g
                            select new { g.Key, Times = g.Count(), Last = g.Max() }).ToListAsync(ct);
        // What waits for its other side, or goes to an account without transactions, such as super.
        var marked = await (from t in db.Transactions
                            where t.TransferAccountId != null && t.TransferId == null && (t.LinkedBy == LinkSource.None || t.LinkedBy == LinkSource.Person)
                            group t.Date by new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText, Other = t.TransferAccountId!.Value } into g
                            select new { g.Key, Times = g.Count(), Last = g.Max() }).ToListAsync(ct);
        foreach (var way in linked.Concat(marked)) routes.Confirmed(way.Key.AccountId, way.Key.MoneyIn, PaymentLinker.Words(way.Key.MatchText), way.Key.Other, way.Times, way.Last);
        if (routes.IsEmpty) return routes;
        var undone = await db.Transactions.Where(t => t.LinkedBy == LinkSource.Undone).GroupBy(t => new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText })
            .Select(g => new { g.Key, Times = g.Count() }).ToListAsync(ct);
        foreach (var way in undone) routes.Against(way.Key.AccountId, way.Key.MoneyIn, PaymentLinker.Words(way.Key.MatchText), way.Times);
        return routes;
    }

    /// <summary>What is certain among everything that isn't linked yet, however old.</summary>
    /// <param name="only">The transactions to mark one side of, where only those can have become certain; null for every one.</param>
    /// <param name="said">Words on an account that a person says now aren't a refund's.</param>
    public static async Task<LearntPlan> PlanAsync(
        ProsperaDbContext db, TransferRoutes routes, IReadOnlyCollection<Guid>? only, CancellationToken ct, (Guid AccountId, string Words)? said = null)
    {
        if (routes.IsEmpty) return LearntPlan.Nothing;
        var free = await TransferCandidates.FreeAsync(db, ct);
        var waiting = await TransferCandidates.WaitingAsync(db, ct);
        var ids = free.Select(c => c.Id).Concat(waiting.SelectMany(w => new[] { w.OutId, w.InId })).Distinct().ToArray();
        var rows = ids.Length == 0 ? [] : await SidesAsync(db.Transactions.Where(t => ids.Contains(t.Id)), ct);
        LeaveToWaiting(rows, waiting);
        var (pairs, open) = RouteMatcher.Pair(rows, routes);
        if (pairs.Count > 0)
        {
            // Only now, because it reads every purchase. Refusing some can only leave fewer pairs.
            await RefuseRefundsAsync(db, rows, said, ct);
            (pairs, open) = RouteMatcher.Pair(rows, routes);
        }

        return new(pairs, await OneSidedAsync(db, routes, only, [.. open, .. pairs.SelectMany(p => new[] { p.OutId, p.InId })], said, ct));
    }

    /// <summary>The others that say the same as one transaction: in its account, the same way, with its words, not a transfer, and refused by nothing.</summary>
    public static async Task<IReadOnlyList<Guid>> AlikeAsync(ProsperaDbContext db, TransactionEntity one, CancellationToken ct)
    {
        var words = PaymentLinker.Words(one.MatchText);
        if (words.Length == 0 || one.AmountCents == 0) return [];
        var moneyIn = one.AmountCents > 0;
        var free = db.Transactions.AsNoTracking().Where(t => t.AccountId == one.AccountId && t.Id != one.Id && t.AmountCents != 0 && t.AmountCents > 0 == moneyIn
            && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.LinkedBy != LinkSource.Undone && (t.CategoryId == null || t.CategorisedBy == CategorySource.Bank));
        // The descriptions first: an account has far fewer of them with these words than transactions.
        var texts = (await free.Select(t => t.MatchText).Distinct().ToListAsync(ct)).Where(text => PaymentLinker.Words(text) == words).ToArray();
        if (texts.Length == 0) return [];
        var alike = await free.Where(t => texts.Contains(t.MatchText)).ToListAsync(ct);
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, alike, ct, (one.AccountId, words));
        return [.. alike.Where(t => !refunds.Contains(t.Id)).Select(t => t.Id)];
    }

    /// <summary>What can be done with those once a person says where one of them went: nothing with one that has two answers, or whose other side should be there.</summary>
    public static async Task<LearntPlan> AlikePlanAsync(ProsperaDbContext db, TransactionEntity one, Guid other, CancellationToken ct)
    {
        var alike = (await AlikeAsync(db, one, ct)).ToHashSet();
        if (alike.Count == 0) return LearntPlan.Nothing;
        var routes = await RoutesAsync(db, ct);
        var words = PaymentLinker.Words(one.MatchText);
        routes.Said(new(one.Id, one.AccountId, one.Date, one.AmountCents, words), other);
        var plan = await PlanAsync(db, routes, alike, ct, (one.AccountId, words));
        return new([.. plan.Pairs.Where(p => alike.Contains(p.OutId) || alike.Contains(p.InId))], [.. plan.OneSided.Where(s => alike.Contains(s.Id))]);
    }

    /// <summary>
    /// What came for a side that waits four to ten days away is that one's, or a person's to choose, unless something nearer came for it too.
    /// </summary>
    private static void LeaveToWaiting(List<TransferSide> rows, IReadOnlyList<Suggestion> waiting)
    {
        if (waiting.Count == 0) return;
        var byId = rows.ToDictionary(r => r.Id);
        var held = new HashSet<Guid>();
        foreach (var side in waiting.Where(w => byId.ContainsKey(w.OutId) && byId.ContainsKey(w.InId)).Select(w => (Out: byId[w.OutId], In: byId[w.InId]))
            .Select(p => p.Out.WaitsFor is not null ? (Waits: p.Out, Came: p.In) : (Waits: p.In, Came: p.Out)).GroupBy(p => p.Waits.Id))
        {
            if (side.All(p => Math.Abs(p.Came.Date.DayNumber - p.Waits.Date.DayNumber) > TransferMatcher.MaxDaysApart)) held.UnionWith(side.Select(p => p.Came.Id));
        }

        for (var i = 0; i < rows.Count; i++) if (held.Contains(rows[i].Id)) rows[i] = rows[i] with { Refused = true };
    }

    private static async Task RefuseRefundsAsync(ProsperaDbContext db, List<TransferSide> rows, (Guid AccountId, string Words)? said, CancellationToken ct)
    {
        var arrived = rows.Where(r => r.AmountCents > 0 && r.WaitsFor is null && !r.Refused).Select(r => r.Id).ToArray();
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, await db.Transactions.AsNoTracking().Where(t => arrived.Contains(t.Id)).ToListAsync(ct), ct, said);
        for (var i = 0; i < rows.Count; i++) if (refunds.Contains(rows[i].Id)) rows[i] = rows[i] with { Refused = true };
    }

    private static async Task<IReadOnlyList<LearntSide>> OneSidedAsync(
        ProsperaDbContext db, TransferRoutes routes, IReadOnlyCollection<Guid>? only, HashSet<Guid> open, (Guid AccountId, string Words)? said, CancellationToken ct)
    {
        var ways = routes.AlwaysTo;
        if (ways.Count == 0) return [];
        var targets = ways.SelectMany(w => w).Distinct().ToArray();
        // A closed account takes nothing that Prospera marks by itself.
        var recorded = (await db.Accounts.Where(a => targets.Contains(a.Id) && a.ClosedOn == null)
                .Select(a => new { a.Id, First = db.Transactions.Where(t => t.AccountId == a.Id).Min(t => (DateOnly?)t.Date), Last = db.Transactions.Where(t => t.AccountId == a.Id).Max(t => (DateOnly?)t.Date) })
                .ToListAsync(ct))
            .ToDictionary(a => a.Id, a => a is { First: { } first, Last: { } last } ? ((DateOnly First, DateOnly Last)?)(first, last) : null);
        var found = new List<LearntSide>();
        foreach (var way in ways)
        {
            var records = way.Where(recorded.ContainsKey).Select(id => recorded[id]).ToList();
            if (records.Count == 0) continue;
            var rows = db.Transactions.Where(t => t.AccountId == way.Key && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.LinkedBy != LinkSource.Undone
                && (t.CategoryId == null || t.CategorisedBy == CategorySource.Bank) && db.Accounts.Any(a => a.Id == t.AccountId && a.ClosedOn == null));
            if (only is not null) rows = rows.Where(t => only.Contains(t.Id));
            if (records.TrueForAll(r => r is not null))
            {
                // Only the days that some account's records don't reach, which are few.
                var (before, from) = (records.Max(r => r!.Value.First), records.Min(r => r!.Value.Last).AddDays(-TransferMatcher.MaxDaysApart));
                rows = rows.Where(t => t.Date < before || t.Date >= from);
            }

            found.AddRange(RouteMatcher.OneSided(await SidesAsync(rows, ct), routes, open, recorded));
        }

        if (found.Count == 0) return found;
        var marked = found.Select(f => f.Id).ToArray();
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, await db.Transactions.AsNoTracking().Where(t => marked.Contains(t.Id) && t.AmountCents > 0).ToListAsync(ct), ct, said);
        return [.. found.Where(f => !refunds.Contains(f.Id))];
    }

    private static async Task<List<TransferSide>> SidesAsync(IQueryable<TransactionEntity> rows, CancellationToken ct) =>
    [
        .. (await rows.Select(t => new { t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, t.TransferAccountId, t.IsSplit, t.LinkedBy, t.CategoryId, t.CategorisedBy }).ToListAsync(ct))
            .Select(t => new TransferSide(t.Id, t.AccountId, t.Date, t.AmountCents, PaymentLinker.Words(t.MatchText),
                t.IsSplit || t.LinkedBy == LinkSource.Undone || (t.CategoryId is not null && t.CategorisedBy != CategorySource.Bank), t.TransferAccountId)),
    ];
}
