using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>What <see cref="TransferRoutes"/> makes certain now: pairs to link, and sides to mark whose other side isn't here.</summary>
internal sealed record LearntPlan(IReadOnlyList<LearntPair> Pairs, IReadOnlyList<LearntSide> OneSided)
{
    public static LearntPlan Nothing { get; } = new([], []);
    public bool IsEmpty => Pairs.Count + OneSided.Count == 0;

    /// <summary>What both say.</summary>
    public LearntPlan And(LearntPlan other)
    {
        var (pairs, sides) = (other.Pairs.Select(p => (p.OutId, p.InId)).ToHashSet(), other.OneSided.Select(s => (s.Id, s.OtherAccountId)).ToHashSet());
        return new([.. Pairs.Where(p => pairs.Contains((p.OutId, p.InId)))], [.. OneSided.Where(s => sides.Contains((s.Id, s.OtherAccountId)))]);
    }
}

/// <summary>What people have said so far: where words went, and which part of a description is its words.</summary>
internal sealed record Learnt(TransferWords Words, TransferRoutes Routes)
{
    /// <summary>What Prospera may usually have linked would have it wary of other words between the same accounts.</summary>
    public void MayHaveLinked(LeftOpen left)
    {
        foreach (var (one, other) in left.Pairs.SelectMany(p => new[] { (p.Out, p.In), (p.In, p.Out) }))
        {
            Routes.MayHaveLinked(one.AccountId, one.AmountCents > 0, Words.Of(one.AccountId, one.AmountCents > 0, one.MatchText), other.AccountId);
        }
    }
}

/// <summary>Reads what is needed to say which transfers are certain from those people confirmed. Changes nothing.</summary>
internal static class LearntTransfers
{
    /// <summary>What tells a reference from a number that says where the money went.</summary>
    public static async Task<TransferWords> WordsAsync(ProsperaDbContext db, CancellationToken ct) =>
        new((await db.Transactions.Where(t => Regex.IsMatch(t.MatchText, "[0-9]")).GroupBy(t => new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText })
                .Select(g => new { g.Key, Times = g.Count() }).ToListAsync(ct))
            .Select(g => (g.Key.AccountId, g.Key.MoneyIn, g.Key.MatchText, g.Times)));

    /// <summary>
    /// Where words have gone, by what people linked, marked and undid. Only a side that a person chose teaches: one that came for a person's mark may have come
    /// for something else. A transaction that is sorted as something else, split, or pays a bill, speaks against its words.
    /// </summary>
    public static async Task<Learnt> ReadAsync(ProsperaDbContext db, CancellationToken ct)
    {
        var (words, routes) = (await WordsAsync(db, ct), new TransferRoutes());
        var linked = await (from t in db.Transactions
                            where t.TransferId != null && (t.LinkedBy == LinkSource.None || t.LinkedBy == LinkSource.Person)
                            join o in db.Transactions on t.TransferId equals o.TransferId
                            where o.Id != t.Id
                            group t.Date by new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText, Other = o.AccountId } into g
                            select new { g.Key, Times = g.Count(), Last = g.Max() }).ToListAsync(ct);
        // What waits for its other side, or goes to an account without transactions, such as super.
        var marked = await (from t in db.Transactions
                            where t.TransferAccountId != null && t.TransferId == null && (t.LinkedBy == LinkSource.None || t.LinkedBy == LinkSource.Person)
                            group t.Date by new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText, Other = t.TransferAccountId!.Value } into g
                            select new { g.Key, Times = g.Count(), Last = g.Max() }).ToListAsync(ct);
        foreach (var way in linked.Concat(marked)) routes.Confirmed(way.Key.AccountId, way.Key.MoneyIn, words.Of(way.Key.AccountId, way.Key.MoneyIn, way.Key.MatchText), way.Key.Other, way.Times, way.Last);
        if (routes.IsEmpty) return new(words, routes);
        var own = await (from t in db.Transactions
                         where t.TransferId != null && t.LinkedBy == LinkSource.Prospera
                         join o in db.Transactions on t.TransferId equals o.TransferId
                         where o.Id != t.Id
                         select new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText, Other = o.AccountId }).Distinct().ToListAsync(ct);
        foreach (var way in own) routes.Linked(way.AccountId, way.MoneyIn, words.Of(way.AccountId, way.MoneyIn, way.MatchText), way.Other);
        var against = await db.Transactions.Where(t => t.TransferId == null && t.TransferAccountId == null
                && (t.LinkedBy == LinkSource.Undone || t.IsSplit || (t.CategoryId != null && t.CategorisedBy != CategorySource.Bank)
                    || db.RecurringItems.Any(i => i.AccountId == t.AccountId && i.Kind != RecurringKind.Transfer && i.MatchText != "" && t.MatchText.Contains(i.MatchText))))
            .GroupBy(t => new { t.AccountId, MoneyIn = t.AmountCents > 0, t.MatchText }).Select(g => new { g.Key, Times = g.Count() }).ToListAsync(ct);
        foreach (var way in against) routes.Against(way.Key.AccountId, way.Key.MoneyIn, words.Of(way.Key.AccountId, way.Key.MoneyIn, way.Key.MatchText), way.Times);
        return new(words, routes);
    }

    /// <summary>What is certain among everything that isn't linked yet, however old.</summary>
    /// <param name="only">The transactions that just came: only pairs with one of them, and only their sides alone; null for everything.</param>
    /// <param name="said">Words on an account that a person says now aren't a refund's.</param>
    public static async Task<LearntPlan> PlanAsync(
        ProsperaDbContext db, Learnt learnt, ByItself<TransferRules> rules, LeftOpen left, IReadOnlyCollection<Guid>? only, CancellationToken ct, (Guid AccountId, string Words)? said = null)
    {
        learnt.MayHaveLinked(left);
        LearntPlan? agreed = null;
        // As it is, and as if what would usually wait did.
        LeftOpen?[] states = left.Unmarked.Count == 0 ? [null] : [null, left];
        foreach (var (each, waits) in rules.Each.SelectMany(r => states.Select(s => (r, s))))
        {
            var plan = await PlanAsync(db, learnt, each, waits, only, ct, said);
            agreed = agreed?.And(plan) ?? plan;
            if (agreed.IsEmpty) break;
        }

        return agreed ?? LearntPlan.Nothing;
    }

    private static async Task<LearntPlan> PlanAsync(
        ProsperaDbContext db, Learnt learnt, TransferRules rules, LeftOpen? left, IReadOnlyCollection<Guid>? only, CancellationToken ct, (Guid AccountId, string Words)? said)
    {
        var routes = learnt.Routes;
        if (routes.IsEmpty) return LearntPlan.Nothing;
        var free = await TransferCandidates.FreeAsync(db, rules.DaysApart, ct);
        var waiting = await TransferCandidates.WaitingAsync(db, rules, ct);
        var waits = left?.Unmarked.ToDictionary(u => u.Row.Id, u => u.Other) ?? [];
        // One that would wait itself is nobody's other side.
        waiting.AddRange((left?.CameFor(rules) ?? []).Where(c => !waits.ContainsKey(c.Came.Id))
            .Select(c => c.Waits.AmountCents < 0 ? new Suggestion(c.Waits.Id, c.Came.Id, false) : new Suggestion(c.Came.Id, c.Waits.Id, false)));
        var ids = free.Select(c => c.Id).Concat(waiting.SelectMany(w => new[] { w.OutId, w.InId })).Distinct().ToArray();
        var rows = ids.Length == 0 ? [] : await SidesAsync(db.Transactions.Where(t => ids.Contains(t.Id)), learnt.Words, ct);
        for (var i = 0; i < rows.Count; i++) if (waits.TryGetValue(rows[i].Id, out var other)) rows[i] = rows[i] with { WaitsFor = other };
        LeaveToWaiting(rows, waiting, rules.DaysApart);
        var (pairs, open) = RouteMatcher.Pair(rows, routes, rules.DaysApart);
        if (pairs.Count > 0)
        {
            // Only now, because it reads every purchase. Refusing some can only leave fewer pairs.
            await RefuseRefundsAsync(db, rows, learnt.Words, said, ct);
            (pairs, open) = RouteMatcher.Pair(rows, routes, rules.DaysApart);
        }

        var alone = await OneSidedAsync(db, learnt, rules, only, [.. open, .. waits.Keys, .. waiting.Where(_ => left is not null).SelectMany(w => new[] { w.OutId, w.InId }), .. pairs.SelectMany(p => new[] { p.OutId, p.InId })], said, ct);
        return new(only is null ? pairs : [.. pairs.Where(p => only.Contains(p.OutId) || only.Contains(p.InId))], alone);
    }

    /// <summary>The others that say the same as one transaction: in its account, the same way, with its words, not a transfer, and refused by nothing.</summary>
    public static async Task<IReadOnlyList<Guid>> AlikeAsync(ProsperaDbContext db, TransactionEntity one, TransferWords words, CancellationToken ct)
    {
        var moneyIn = one.AmountCents > 0;
        var says = words.Of(one.AccountId, moneyIn, one.MatchText);
        if (says.Length == 0 || one.AmountCents == 0) return [];
        var free = db.Transactions.AsNoTracking().Where(t => t.AccountId == one.AccountId && t.Id != one.Id && t.AmountCents != 0 && t.AmountCents > 0 == moneyIn
            && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.LinkedBy != LinkSource.Undone && (t.CategoryId == null || t.CategorisedBy == CategorySource.Bank));
        // The descriptions first: an account has far fewer of them with these words than transactions.
        var texts = (await free.Select(t => t.MatchText).Distinct().ToListAsync(ct)).Where(text => words.Of(one.AccountId, moneyIn, text) == says).ToArray();
        if (texts.Length == 0) return [];
        var alike = await free.Where(t => texts.Contains(t.MatchText)).ToListAsync(ct);
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, alike, words, ct, (one.AccountId, says));
        return [.. alike.Where(t => !refunds.Contains(t.Id)).Select(t => t.Id)];
    }

    /// <summary>What can be done with those once a person says where one of them went: nothing with one that has two answers, or whose other side should be there.</summary>
    public static async Task<LearntPlan> AlikePlanAsync(ProsperaDbContext db, TransactionEntity one, Guid other, ByItself<TransferRules> rules, LeftOpen left, CancellationToken ct)
    {
        var learnt = await ReadAsync(db, ct);
        var alike = (await AlikeAsync(db, one, learnt.Words, ct)).ToHashSet();
        if (alike.Count == 0) return LearntPlan.Nothing;
        var words = learnt.Words.Of(one.AccountId, one.AmountCents > 0, one.MatchText);
        learnt.Routes.Said(new(one.Id, one.AccountId, one.Date, one.AmountCents, words), other);
        var plan = await PlanAsync(db, learnt, rules, left, alike, ct, (one.AccountId, words));
        var reason = $"someone said so of one like it, on {PaymentLinker.Day(one.Date)}";
        return new([.. plan.Pairs.Select(p => p with { Reason = reason })], [.. plan.OneSided.Select(s => s with { Reason = reason })]);
    }

    /// <summary>
    /// What came for a side that waits, and wasn't taken for it when it came, is that one's or a person's to choose where it came further away than two sides usually are, or is one of several
    /// in all of the days that it waits. One that is close to another waiting side is that one's, and stands in nobody's way.
    /// </summary>
    private static void LeaveToWaiting(List<TransferSide> rows, IReadOnlyList<Suggestion> waiting, int daysApart)
    {
        if (waiting.Count == 0) return;
        var byId = rows.ToDictionary(r => r.Id);
        var held = new HashSet<Guid>();
        var pairs = waiting.Where(w => byId.ContainsKey(w.OutId) && byId.ContainsKey(w.InId)).Select(w => (Out: byId[w.OutId], In: byId[w.InId]))
            .Select(p => p.Out.WaitsFor is not null ? (Waits: p.Out, Came: p.In) : (Waits: p.In, Came: p.Out)).ToList();
        var close = pairs.Where(IsClose).ToLookup(p => p.Came.Id, p => p.Waits.Id);
        foreach (var side in pairs.GroupBy(p => p.Waits.Id))
        {
            var could = side.Where(p => IsClose(p) || !close[p.Came.Id].Any()).ToList();
            if (could.Count > 1 || !could.Exists(IsClose)) held.UnionWith(could.Select(p => p.Came.Id));
        }

        bool IsClose((TransferSide Waits, TransferSide Came) p) => Math.Abs(p.Came.Date.DayNumber - p.Waits.Date.DayNumber) <= daysApart;

        for (var i = 0; i < rows.Count; i++) if (held.Contains(rows[i].Id)) rows[i] = rows[i] with { Refused = true };
    }

    private static async Task RefuseRefundsAsync(ProsperaDbContext db, List<TransferSide> rows, TransferWords words, (Guid AccountId, string Words)? said, CancellationToken ct)
    {
        var arrived = rows.Where(r => r.AmountCents > 0 && r.WaitsFor is null && !r.Refused).Select(r => r.Id).ToArray();
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, await db.Transactions.AsNoTracking().Where(t => arrived.Contains(t.Id)).ToListAsync(ct), words, ct, said);
        for (var i = 0; i < rows.Count; i++) if (refunds.Contains(rows[i].Id)) rows[i] = rows[i] with { Refused = true };
    }

    private static async Task<IReadOnlyList<LearntSide>> OneSidedAsync(
        ProsperaDbContext db, Learnt learnt, TransferRules rules, IReadOnlyCollection<Guid>? only, HashSet<Guid> open, (Guid AccountId, string Words)? said, CancellationToken ct)
    {
        var routes = learnt.Routes;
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
                var (before, from) = (records.Max(r => r!.Value.First), records.Min(r => r!.Value.Last).AddDays(-rules.DaysApart));
                rows = rows.Where(t => t.Date < before || t.Date >= from);
            }

            found.AddRange(RouteMatcher.OneSided(await SidesAsync(rows, learnt.Words, ct), routes, open, recorded, rules.DaysApart));
        }

        if (found.Count == 0) return found;
        var marked = found.Select(f => f.Id).ToArray();
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, await db.Transactions.AsNoTracking().Where(t => marked.Contains(t.Id) && t.AmountCents > 0).ToListAsync(ct), learnt.Words, ct, said);
        return [.. found.Where(f => !refunds.Contains(f.Id))];
    }

    private static async Task<List<TransferSide>> SidesAsync(IQueryable<TransactionEntity> rows, TransferWords words, CancellationToken ct) =>
    [
        .. (await rows.Select(t => new { t.Id, t.AccountId, t.Date, t.AmountCents, t.MatchText, t.TransferAccountId, t.IsSplit, t.LinkedBy, t.CategoryId, t.CategorisedBy }).ToListAsync(ct))
            .Select(t => new TransferSide(t.Id, t.AccountId, t.Date, t.AmountCents, words.Of(t.AccountId, t.AmountCents > 0, t.MatchText),
                t.IsSplit || t.LinkedBy == LinkSource.Undone || (t.CategoryId is not null && t.CategorisedBy != CategorySource.Bank), t.TransferAccountId)),
    ];
}
