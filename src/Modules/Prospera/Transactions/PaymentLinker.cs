using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Transactions;

/// <summary>
/// What Prospera links by itself when transactions arrive, and only when it is certain, which is never when there are two ways to pair a transaction that would count differently: a side that was
/// waiting for this one, a pair there is other evidence for, a recurring transfer whose other side isn't here yet, and what goes where people said the same words go. Each is written down with why,
/// shown, and undone in one tap. What passed straight through one account is only zeroed out while neither side fits another, and gives way when one arrives that does: whichever file came first, it ends the same. It moves no money and changes no amount.
/// </summary>
public sealed class PaymentLinker(
    ProsperaDbContext db, ChangeRecorder changes, RecurringOccurrences occurrences, PaymentSettler settler, StraightThroughFinder through, HomeChoices home, TimeProvider time)
{
    /// <summary>How the change record names it.</summary>
    public const string Name = "Prospera";

    /// <summary>What it has linked or marked, and which of those waited for the very account that the other side is on.</summary>
    private readonly List<TransactionEntity> linked = [];
    private readonly HashSet<Guid> waited = [];
    /// <summary>What it zeroed out, took back, or let give way to a transfer.</summary>
    private readonly List<TransactionEntity> altered = [];
    /// <summary>The lot that this is done in; null until something is.</summary>
    private LinkLotEntity? lot;
    private LinkLotOrigin origin;

    /// <summary>The lot's id, which makes the lot the first time.</summary>
    private Guid Lot()
    {
        if (lot is null) db.LinkLots.Add(lot = new() { Id = Guid.CreateVersion7(), At = time.GetUtcNow(), Origin = origin });
        return lot.Id;
    }

    private void Begin(LinkLotOrigin why)
    {
        db.ChangeTracker.Clear();
        linked.Clear();
        waited.Clear();
        altered.Clear();
        (lot, origin) = (null, why);
    }

    /// <summary>
    /// Links what the transactions just added make certain. Its own database transaction, after theirs is saved, with every
    /// account locked, so that two at once take turns. Who added them must be known already.
    /// </summary>
    public async Task LinkAsync(IReadOnlyCollection<Guid> added, CancellationToken ct)
    {
        if (added.Count == 0) return;
        Begin(LinkLotOrigin.Arrived);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LinkArrivedAsync(added, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// The same for what a confirmed import saved, once: it says itself that it's still to be done, and stops saying so in the same database transaction. So it can be asked again, and by two at
    /// once, and an import that was cut off after it was saved is linked by <see cref="Imports.ImportLinker"/>.
    /// </summary>
    /// <returns>Whether it was still to be done.</returns>
    public async Task<bool> LinkImportAsync(Guid id, CancellationToken ct)
    {
        Begin(LinkLotOrigin.Arrived);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Before the accounts, as removing it has them.
        if (await db.Imports.Where(i => i.Id == id && i.LinkDue != null).ExecuteUpdateAsync(set => set.SetProperty(i => i.LinkDue, (DateTimeOffset?)null).SetProperty(i => i.LinkTries, (short)0), ct) == 0) return false;
        await LinkArrivedAsync(await db.Transactions.Where(t => t.ImportId == id && db.Imports.Any(i => i.Id == id && i.State == ImportState.Confirmed)).Select(t => t.Id).ToListAsync(ct), ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task LinkArrivedAsync(IReadOnlyCollection<Guid> added, CancellationToken ct)
    {
        if (added.Count == 0) return;
        var accounts = await db.LockAccountsAsync(await db.Accounts.Select(a => a.Id).ToListAsync(ct), ct);
        var fresh = added.ToHashSet();
        var newRows = await db.Transactions.AsNoTracking().Where(t => added.Contains(t.Id)).ToListAsync(ct);
        if (newRows.Count == 0) return;

        // The usual rules, whatever the home chose: that changes what is suggested, never what is done without asking.
        var rules = TransferRules.Usually;
        var (suggested, clear) = TransferMatcher.Sides(await TransferCandidates.FreeAsync(db, rules.DaysApart, ct), rules.DaysApart, new(ct));
        var (first, last) = (newRows.Min(r => r.Date), newRows.Max(r => r.Date));
        // What fits a side that is waiting is that one's, or a person's to choose.
        var learnt = await LearntTransfers.ReadAsync(db, ct);
        var fits = await CompleteAsync(fresh, first, last, suggested, learnt, rules, accounts, ct);

        await db.SaveChangesAsync(ct);
        await TakeBackAsync(newRows, accounts, ct);
        if (home.Get(TransferSettings.PairStraightThrough)) await PairStraightThroughAsync(fresh, accounts, ct);
        var paid = await PaidTransfersAsync(first, last, ct);
        // Off is off: only the other side of what is already marked is still found.
        var byItself = home.Get(TransferSettings.LinkBothSides);
        if (byItself) await LinkCertainAsync(clear, fresh, fits, paid, learnt, accounts, ct);
        // The bank's word gives way to the transfer. Undoing the link puts it back.
        await ClearedCategories.ClearAsync(db, changes, linked, ct);
        await db.SaveChangesAsync(ct);
        if (byItself) await MarkRecurringAsync([.. fresh.Except(suggested).Except(fits)], paid, accounts, ct);
        await ClearedCategories.ClearAsync(db, changes, linked, ct);
        await db.SaveChangesAsync(ct);
        // Only what came now. What was there before waits for someone to ask, on the Transfers page.
        await LinkLearntAsync(Chosen(await LearntTransfers.PlanAsync(db, learnt, fresh, ct)), accounts, ct);
        // A credit that was taken for a refund is a payment after all.
        await PaymentSettler.DissolveAsync(db, changes, linked, ct, waited);
        await db.SaveChangesAsync(ct);
        // What came in may be the payment, or the purchases that an earlier one was for.
        // A payment can have waited on its card for the account it came from.
        (first, last) = (linked.Select(r => r.Date).Append(first).Min(), linked.Select(r => r.Date).Append(last).Max());
        await settler.SettleCertainAsync([.. accounts.Keys], first.AddDays(-rules.WaitingDays), last.AddDays(rules.SettleDays), ct);
        SayEarlier(newRows, accounts);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Takes back what Prospera zeroed out by itself, however long ago, where the amount has come in and gone out again since: it is a regular payment, so a person is asked about each. Their figures
    /// change, which the import says. Whoever zeroes one out after that has said so, and it stays.
    /// </summary>
    private async Task TakeBackAsync(IReadOnlyList<TransactionEntity> newRows, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var again = (await through.CameAgainAsync(newRows, ct)).ToArray();
        if (again.Length == 0) return;
        var rows = await db.Transactions.Where(t => again.Contains(t.Id)).ToListAsync(ct);
        altered.AddRange(await TransferLinks.ClearAsync(db, changes, rows, accounts, ct, why: "the same amount came and went again"));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Writes down on an import that what was there before it counts differently now, for its page to say.</summary>
    private void SayEarlier(IReadOnlyList<TransactionEntity> newRows, IReadOnlyDictionary<Guid, AccountEntity> accounts)
    {
        var (fresh, import) = (newRows.Select(r => r.Id).ToHashSet(), newRows.Select(r => r.ImportId).FirstOrDefault(id => id is not null));
        var earlier = altered.Where(r => !fresh.Contains(r.Id)).DistinctBy(r => r.Id).ToList();
        if (import is not { } id || earlier.Count == 0) return;
        changes.Record(RecordTypes.Import, id, EarlierChanged,
            FieldChange.Between([], [new("account", accounts[newRows[0].AccountId].Name), RecordedField.Date("date", earlier.Min(r => r.Date)), new("count", earlier.Count.ToString(CultureInfo.InvariantCulture))]));
    }

    /// <summary>What the change record calls it on an import, when what was there before it counts differently.</summary>
    internal const string EarlierChanged = "earlier_changed";

    /// <summary>Zeroes out what came in and went straight out of one account, where it is certain and one of the two just came.</summary>
    private async Task PairStraightThroughAsync(HashSet<Guid> fresh, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var pairs = (await through.FindAsync(ct, onlyCertain: true)).Where(p => fresh.Contains(p.OutId) || fresh.Contains(p.InId)).ToList();
        if (pairs.Count == 0) return;
        var ids = pairs.SelectMany(p => new[] { p.OutId, p.InId }).ToArray();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        foreach (var pair in pairs)
        {
            var (id, outgoing, incoming) = (Guid.CreateVersion7(), rows[pair.OutId], rows[pair.InId]);
            foreach (var row in new[] { outgoing, incoming }) (row.TransferId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (id, LinkSource.Prospera, Short(pair.Reason), Lot());
            Record(id, outgoing, incoming, accounts, pair.Reason);
        }

        linked.AddRange(rows.Values);
        altered.AddRange(rows.Values);
        await ClearedCategories.ClearAsync(db, changes, rows.Values, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Undoes what Prospera zeroed out as gone straight through, where one of these is about to be linked to another account: the real transfer wins. The other of the two is an ordinary transaction
    /// again. Only Prospera's own: what a person said is theirs to undo.
    /// </summary>
    /// <returns>The reason to give, which says so.</returns>
    private async Task<string> GiveWayAsync(string reason, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct, params TransactionEntity[] rows)
    {
        var passed = rows.Where(r => r.TransferId is not null).ToList();
        if (passed.Count == 0) return reason;
        if (passed.Exists(r => r.LinkedBy != LinkSource.Prospera)) throw new InvalidOperationException("What a person zeroed out is only undone by a person.");
        altered.AddRange(await TransferLinks.ClearAsync(db, changes, passed, accounts, ct, why: "one of them is a transfer with another account"));
        return reason + ", so it didn't only pass through";
    }

    /// <summary>What the household lets Prospera do by itself.</summary>
    private LearntPlan Chosen(LearntPlan plan) => new(home.Get(TransferSettings.LinkBothSides) ? plan.Pairs : [], home.Get(TransferSettings.MarkOneSide) ? plan.OneSided : []);

    /// <summary>
    /// Links everything that what people confirmed makes certain, however old, because someone asked: the pairs, or what has only one side here. Its own
    /// database transaction, with every account locked. Who asks must be known already. Returns what it did, to undo it together.
    /// </summary>
    public Task<LinkedLot> LinkLearntAsync(bool oneSide, CancellationToken ct) => LinkLotAsync(LinkLotOrigin.Asked,
        async () => await LearntTransfers.PlanAsync(db, await LearntTransfers.ReadAsync(db, ct), null, ct) is var plan && oneSide ? plan with { Pairs = [] } : plan with { OneSided = [] }, ct);

    /// <summary>The same after a person linked one, with what the household lets it do by itself.</summary>
    public Task<LinkedLot> LinkFollowingAsync(CancellationToken ct) =>
        LinkLotAsync(LinkLotOrigin.Followed, async () => Chosen(await LearntTransfers.PlanAsync(db, await LearntTransfers.ReadAsync(db, ct), null, ct)), ct);

    /// <summary>
    /// The same for the others that say the same as one a person linked or marked, because that person said so. Prospera chose which they are, so they teach nothing.
    /// </summary>
    public Task<LinkedLot> LinkAlikeAsync(Guid id, Guid other, CancellationToken ct) => LinkLotAsync(LinkLotOrigin.Alike,
        async () => await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) is { } one ? await LearntTransfers.AlikePlanAsync(db, one, other, ct) : LearntPlan.Nothing, ct);

    private async Task<LinkedLot> LinkLotAsync(LinkLotOrigin why, Func<Task<LearntPlan>> planned, CancellationToken ct)
    {
        Begin(why);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync(await db.Accounts.Select(a => a.Id).ToListAsync(ct), ct);
        var plan = await planned();
        if (plan.IsEmpty) return new();
        await LinkLearntAsync(plan, accounts, ct);
        await PaymentSettler.DissolveAsync(db, changes, linked, ct, waited);
        await db.SaveChangesAsync(ct);
        var (first, last) = (linked.Min(r => r.Date), linked.Max(r => r.Date));
        await settler.SettleCertainAsync([.. linked.Select(r => r.AccountId).Distinct()], first, last, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = plan.Pairs.Count + plan.OneSided.Count, WaitingCount = plan.OneSided.Count, Token = Lot().ToString() };
    }

    private async Task LinkLearntAsync(LearntPlan plan, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        if (plan.IsEmpty) return;
        var ids = plan.Pairs.SelectMany(p => new[] { p.OutId, p.InId }).Concat(plan.OneSided.Select(s => s.Id)).ToArray();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var now = new List<TransactionEntity>(rows.Count);
        foreach (var (outId, inId, why) in plan.Pairs)
        {
            var (outgoing, incoming) = (rows[outId], rows[inId]);
            var reason = await GiveWayAsync(why, accounts, ct, outgoing, incoming);
            var id = Guid.CreateVersion7();
            foreach (var row in new[] { outgoing, incoming })
            {
                // A side that was waiting keeps who said it was a transfer, and why.
                if (row.TransferAccountId is null) (row.LinkedBy, row.LinkedReason, row.LinkLotId) = (LinkSource.Prospera, Short(reason), Lot());
                else waited.Add(row.Id);
                (row.TransferId, row.TransferAccountId) = (id, null);
                now.Add(row);
            }

            Record(id, outgoing, incoming, accounts, reason);
        }

        foreach (var (id, other, reason) in plan.OneSided)
        {
            Mark(rows[id], accounts[other], reason);
            now.Add(rows[id]);
        }

        linked.AddRange(now);
        await ClearedCategories.ClearAsync(db, changes, now, ct);
        await db.SaveChangesAsync(ct);
    }

    private void Mark(TransactionEntity row, AccountEntity other, string reason)
    {
        (row.TransferAccountId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (other.Id, LinkSource.Prospera, Short(reason), Lot());
        changes.Record(RecordTypes.Transaction, row.Id, Marked, [new("transfer_account", null, other.Name), new(By, null, Name), new("reason", null, reason)]);
    }

    /// <summary>What the change record calls these.</summary>
    internal const string Marked = "marked", Linked = "linked", By = "by";

    /// <summary>Whether a rule or a person said what it was for. What the bank's word sorted may be a transfer all the same.</summary>
    internal static bool IsSorted(TransactionEntity row) => row.CategoryId is not null && row.CategorisedBy != CategorySource.Bank;

    /// <summary>
    /// Links the sides that were waiting to what has arrived for them, where each is the only one that fits the other as near as two banks date one transfer (<see cref="TransferRules.DaysApart"/>), or
    /// failing that within the days a transfer can take. Nothing else on that account may fit in all of those, unless it is as clearly another waiting side's, and what has a
    /// category, looks like a refund, or says what always came from another account is left for a person. Returns everything that fits a side that was waiting, linked or not.
    /// </summary>
    private async Task<HashSet<Guid>> CompleteAsync(
        HashSet<Guid> fresh, DateOnly first, DateOnly last, IReadOnlySet<Guid> suggested, Learnt learnt, TransferRules rules, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var withTransactions = accounts.Values.Where(a => a.Source == BalanceSource.Transactions && a.ClosedOn == null).Select(a => a.Id).ToArray();
        // Far enough to see every other side that what fits a new one could belong to.
        var (from, to) = (first.AddDays(-2 * rules.WaitingDays), last.AddDays(2 * rules.WaitingDays));
        var waiting = await db.Transactions
            .Where(t => t.TransferAccountId != null && withTransactions.Contains(t.AccountId) && t.Date >= from && t.Date <= to)
            .ToListAsync(ct);
        if (waiting.Count == 0) return [];

        var amounts = waiting.Select(w => -w.AmountCents).Distinct().ToArray();
        (from, to) = (waiting.Min(w => w.Date).AddDays(-rules.WaitingDays), waiting.Max(w => w.Date).AddDays(rules.WaitingDays));
        var free = (await db.Transactions
            .Where(t => withTransactions.Contains(t.AccountId) && amounts.Contains(t.AmountCents) && t.Date >= from && t.Date <= to
                && t.TransferAccountId == null && !t.IsSplit && t.CategorisedBy != CategorySource.Person && t.LinkedBy != LinkSource.Undone
                // What was zeroed out as gone straight through may be its other side after all.
                && (t.TransferId == null || db.Transactions.Any(o => o.TransferId == t.TransferId && o.Id != t.Id && o.AccountId == t.AccountId)))
            .ToListAsync(ct)).ToLookup(t => t.AmountCents);
        var work = new LongWork(ct);
        var pairs = waiting.SelectMany(w => free[-w.AmountCents]
            .Where(t => Looked() && t.AccountId != w.AccountId && Math.Abs(t.Date.DayNumber - w.Date.DayNumber) is var days
                // Where Prospera marked it, the money may have gone to another account after all.
                && (t.AccountId == w.TransferAccountId ? days <= rules.WaitingDays : w.LinkedBy == LinkSource.Prospera && days <= rules.DaysApart))
            .Select(t => (Waiting: w, Arrived: t))).ToList();
        var (bySide, byArrived) = (pairs.ToLookup(p => p.Waiting.Id), pairs.ToLookup(p => p.Arrived.Id));
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, pairs.Select(p => p.Arrived), learnt.Words, ct);
        // A pair as near as any transfer's sides are comes first: a payment the same as last week's isn't in doubt because of it.
        foreach (var reach in new[] { rules.DaysApart, rules.WaitingDays })
        {
            var done = linked.ToHashSet();
            var near = pairs.Where(p => p.Waiting.TransferId is null && !done.Contains(p.Arrived) && Math.Abs(p.Arrived.Date.DayNumber - p.Waiting.Date.DayNumber) <= reach).ToList();
            var uses = near.SelectMany(p => new[] { p.Waiting.Id, p.Arrived.Id }).CountBy(id => id).ToDictionary();
            foreach (var (side, arrived) in near)
            {
                if (arrived.AccountId != side.TransferAccountId || uses[side.Id] > 1 || uses[arrived.Id] > 1 || suggested.Contains(arrived.Id) || !(fresh.Contains(side.Id) || fresh.Contains(arrived.Id))) continue;
                if (arrived.TransferId is not null && arrived.LinkedBy != LinkSource.Prospera) continue; // A person zeroed it out, so a person is asked.
                if (IsSorted(arrived) || refunds.Contains(arrived.Id) || HasAnother(side, arrived) || IsFromElsewhere(side, arrived)) continue;
                await CompleteOneAsync(side, arrived);
            }
        }

        return [.. pairs.SelectMany(p => new[] { p.Waiting.Id, p.Arrived.Id })];

        bool Looked()
        {
            work.Step();
            return true;
        }

        // The payment may be the further one, and the nearer a refund. What is close to another waiting side is that one's.
        bool HasAnother(TransactionEntity side, TransactionEntity arrived) =>
            bySide[side.Id].Where(p => p.Arrived.Id != arrived.Id && p.Arrived.AccountId == arrived.AccountId)
                .Any(p => !byArrived[p.Arrived.Id].Any(o => Looked() && o.Waiting.Id != side.Id && Math.Abs(o.Arrived.Date.DayNumber - o.Waiting.Date.DayNumber) <= rules.DaysApart));

        // What a person marked is so whatever it says. What Prospera marked by itself may have been learnt otherwise since.
        bool IsFromElsewhere(TransactionEntity side, TransactionEntity arrived) =>
            learnt.Routes.Never(Side(arrived), side.AccountId) || (side.LinkedBy == LinkSource.Prospera && learnt.Routes.Never(Side(side), arrived.AccountId));

        TransferSide Side(TransactionEntity row) => new(row.Id, row.AccountId, row.Date, row.AmountCents, learnt.Words.Of(row.AccountId, row.AmountCents > 0, row.MatchText));

        async Task CompleteOneAsync(TransactionEntity side, TransactionEntity arrived)
        {
            var reason = Short(await GiveWayAsync($"it was waited for since {Day(side.Date)}", accounts, ct, arrived));
            var id = Guid.CreateVersion7();
            // The side that was waiting keeps who said it was a transfer, and why.
            (side.TransferId, side.TransferAccountId) = (id, null);
            (arrived.TransferId, arrived.LinkedBy, arrived.LinkedReason, arrived.LinkLotId) = (id, LinkSource.Prospera, reason, Lot());
            linked.AddRange([side, arrived]);
            waited.Add(side.Id);
            var (outgoing, incoming) = side.AmountCents < 0 ? (side, arrived) : (arrived, side);
            Record(id, outgoing, incoming, accounts, reason);
        }
    }

    private async Task LinkCertainAsync(IReadOnlyList<Suggestion> unambiguous, HashSet<Guid> fresh, HashSet<Guid> fits, IReadOnlyDictionary<Guid, Paid> paid, Learnt learnt,
        IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var clear = unambiguous.Where(s => (fresh.Contains(s.OutId) || fresh.Contains(s.InId)) && !fits.Contains(s.OutId) && !fits.Contains(s.InId)).ToList();
        if (clear.Count == 0) return;
        var ids = clear.SelectMany(s => new[] { s.OutId, s.InId }).ToArray();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var pairs = clear.Select(s => (Out: rows[s.OutId], In: rows[s.InId]))
            .Where(p => new[] { p.Out, p.In }.All(t => !IsSorted(t) && t.LinkedBy != LinkSource.Undone && !t.IsSplit && (t.TransferId is null || t.LinkedBy == LinkSource.Prospera))).ToList();
        if (pairs.Count == 0) return;
        var before = await LinkedByPeopleAsync([.. pairs.Select(p => p.Out.AccountId).Distinct()], learnt.Words, ct);
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, pairs.Select(p => p.In), learnt.Words, ct);

        foreach (var (outgoing, incoming) in pairs)
        {
            string reason;
            // Both have to be the two sides of one date. The other side is found by its amount, which a refund can have too.
            if (paid.TryGetValue(outgoing.Id, out var due) && paid.GetValueOrDefault(incoming.Id) == due && !refunds.Contains(incoming.Id) && due.From == outgoing.AccountId && due.To == incoming.AccountId) reason = $"pays {due.Item}, due {Day(due.Due)}";
            else if (before.TryGetValue((outgoing.AccountId, incoming.AccountId, Words(outgoing), Words(incoming)), out var last) && learnt.Routes.Certain(Side(outgoing), Side(incoming))) reason = $"as on {Day(last)}";
            else continue;

            reason = await GiveWayAsync(reason, accounts, ct, outgoing, incoming);
            var id = Guid.CreateVersion7();
            foreach (var row in new[] { outgoing, incoming }) (row.TransferId, row.LinkedBy, row.LinkedReason, row.LinkLotId) = (id, LinkSource.Prospera, Short(reason), Lot());
            linked.AddRange([outgoing, incoming]);

            Record(id, outgoing, incoming, accounts, reason);
        }

        string Words(TransactionEntity row) => learnt.Words.Of(row.AccountId, row.AmountCents > 0, row.MatchText);
        TransferSide Side(TransactionEntity row) => new(row.Id, row.AccountId, row.Date, row.AmountCents, Words(row));
    }

    /// <summary>Marks what pays a recurring transfer, and whose other side isn't here, as waiting for it.</summary>
    private async Task MarkRecurringAsync(IReadOnlyCollection<Guid> free, IReadOnlyDictionary<Guid, Paid> paid,
        IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var ids = free.Where(paid.ContainsKey).ToArray();
        if (ids.Length == 0) return;
        var rows = await db.Transactions
            .Where(t => ids.Contains(t.Id) && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && (t.CategoryId == null || t.CategorisedBy == CategorySource.Bank) && t.LinkedBy != LinkSource.Undone)
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        if (rows.Count == 0) return;
        var transfers = (await occurrences.ItemsAsync(ct)).Where(i => i is { Kind: RecurringKind.Transfer, OtherAccountId: not null }).ToList();
        foreach (var row in rows)
        {
            var due = paid[row.Id];
            // The bank's words say it, not the amount alone.
            if (!row.MatchText.Contains(due.MatchText, StringComparison.Ordinal)) continue;
            var other = row.AccountId == due.From ? due.To : due.From;
            if (!accounts.TryGetValue(other, out var target) || target.ClosedOn is not null) continue;
            // Another transfer it could pay as well, to somewhere else: a person says which.
            if (transfers.Any(i => (i.AccountId == row.AccountId ? i.OtherAccountId : i.OtherAccountId == row.AccountId ? i.AccountId : other) != other && CouldPay(i, row))) continue;
            var reason = $"pays {due.Item}, due {Day(due.Due)}";
            Mark(row, target, reason);
            linked.Add(row);
        }
    }

    /// <summary>Whether a transaction has a recurring transfer's words, and an amount it could have, from either of its accounts.</summary>
    private static bool CouldPay(RecurringItemEntity item, TransactionEntity row)
    {
        var sign = item.AccountId == row.AccountId ? 1 : -1;
        return OccurrenceMatcher.Recognises(
            RecurringOccurrences.ToDue(item, row.Date) with { AccountId = row.AccountId, OtherAccountId = null, PlannedCents = sign * item.AmountOn(row.Date).AmountCents },
            new(row.Id, row.AccountId, row.Date, row.AmountCents, row.MatchText), PaymentMatch.Usually);
    }

    /// <summary>A recurring transfer's date that a transaction pays. Money goes from <paramref name="From"/> to <paramref name="To"/>.</summary>
    private sealed record Paid(string Item, string MatchText, DateOnly Due, Guid From, Guid To);

    /// <summary>What pays a recurring transfer, by the usual rules.</summary>
    private async Task<IReadOnlyDictionary<Guid, Paid>> PaidTransfersAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var match = PaymentMatch.Usually;
        var found = new Dictionary<Guid, Paid>();
        var reach = match.EarliestDays + match.DaysAfter;
        foreach (var (item, occurrence) in await occurrences.EnteredBetweenAsync(first.AddDays(-reach), last.AddDays(reach), ct, match))
        {
            if (item.Kind != RecurringKind.Transfer || item.OtherAccountId is not { } other || occurrence.State != OccurrenceState.Paid) continue;
            var (from, to) = item.AmountOn(occurrence.Due).AmountCents < 0 ? (item.AccountId, other) : (other, item.AccountId);
            var due = new Paid(item.Name, item.MatchText, occurrence.Due, from, to);
            foreach (var id in new[] { occurrence.TransactionId, occurrence.Other?.Id }.OfType<Guid>()) found.TryAdd(id, due);
        }

        return found;
    }

    /// <summary>The last date a person linked two accounts with each pair of words.</summary>
    private async Task<Dictionary<(Guid, Guid, string, string), DateOnly>> LinkedByPeopleAsync(Guid[] payers, TransferWords words, CancellationToken ct)
    {
        var rows = await (from o in db.Transactions.Where(t => payers.Contains(t.AccountId) && t.TransferId != null && t.AmountCents < 0)
                          join i in db.Transactions on o.TransferId equals i.TransferId
                          where i.Id != o.Id && i.AccountId != o.AccountId && (o.LinkedBy == LinkSource.None || o.LinkedBy == LinkSource.Person) && (i.LinkedBy == LinkSource.None || i.LinkedBy == LinkSource.Person)
                          select new { From = o.AccountId, To = i.AccountId, Out = o.MatchText, In = i.MatchText, o.Date }).ToListAsync(ct);
        return rows.GroupBy(r => (r.From, r.To, words.Of(r.From, false, r.Out), words.Of(r.To, true, r.In))).ToDictionary(g => g.Key, g => g.Max(r => r.Date));
    }

    private void Record(Guid id, TransactionEntity outgoing, TransactionEntity incoming, IReadOnlyDictionary<Guid, AccountEntity> accounts, string reason) =>
        changes.Record(RecordTypes.Transfer, id, Linked,
            [.. FieldChange.Between([], TransferLinks.Describe(outgoing, incoming, accounts)), new(By, null, Name), new("reason", null, reason)]);

    private static string Short(string reason) => reason.Length <= TransactionEntity.ReasonMax ? reason : reason[..TransactionEntity.ReasonMax];

    internal static string Day(DateOnly date) => date.ToString("d MMM", CultureInfo.InvariantCulture);
}
