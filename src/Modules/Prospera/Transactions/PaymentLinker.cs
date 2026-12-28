using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Recurring;

namespace Prospera.Server.Transactions;

/// <summary>
/// What Prospera links by itself when transactions arrive, and only when it is certain, which is never when there are two ways to pair a transaction: a side that was waiting for this one, a
/// pair there is other evidence for, and a recurring transfer whose other side isn't here yet. Each is written down with why,
/// shown, and undone in one tap. It moves no money and changes no amount.
/// </summary>
public sealed partial class PaymentLinker(ProsperaDbContext db, ChangeRecorder changes, RecurringOccurrences occurrences, PaymentSettler settler)
{
    /// <summary>How long after, or before, a side that is waiting the other side's date may be.</summary>
    public const int WaitingDays = 10;
    /// <summary>How the change record names it.</summary>
    public const string Name = "Prospera";

    /// <summary>What it has linked or marked, and which of those waited for the very account that the other side is on.</summary>
    private readonly List<TransactionEntity> linked = [];
    private readonly HashSet<Guid> waited = [];

    /// <summary>
    /// Links what the transactions just added make certain. Its own database transaction, after theirs is saved, with every
    /// account locked, so that two at once take turns. Who added them must be known already.
    /// </summary>
    public async Task LinkAsync(IReadOnlyCollection<Guid> added, CancellationToken ct)
    {
        if (added.Count == 0) return;
        db.ChangeTracker.Clear();
        linked.Clear();
        waited.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync(await db.Accounts.Select(a => a.Id).ToListAsync(ct), ct);
        var fresh = added.ToHashSet();
        var newRows = await db.Transactions.Where(t => added.Contains(t.Id)).Select(t => new { t.Id, t.Date, t.AccountId }).ToListAsync(ct);
        if (newRows.Count == 0) return;

        var suggestions = TransferMatcher.Suggest(await TransferCandidates.FreeAsync(db, ct));
        var suggested = suggestions.SelectMany(s => new[] { s.OutId, s.InId }).ToHashSet();
        var (first, last) = (newRows.Min(r => r.Date), newRows.Max(r => r.Date));
        // What fits a side that is waiting is that one's, or a person's to choose.
        var fits = await CompleteAsync(fresh, first, last, suggested, accounts, ct);

        var paid = await PaidTransfersAsync(first, last, ct);
        await LinkCertainAsync(suggestions, fresh, fits, paid, accounts, ct);
        // The bank's word gives way to the transfer. Undoing the link puts it back.
        await ClearedCategories.ClearAsync(db, changes, linked, ct);
        await db.SaveChangesAsync(ct);
        await MarkRecurringAsync([.. fresh.Except(suggested).Except(fits)], paid, accounts, ct);
        await ClearedCategories.ClearAsync(db, changes, linked, ct);
        // A credit that was taken for a refund is a payment after all.
        await PaymentSettler.DissolveAsync(db, changes, linked, ct, waited);
        await db.SaveChangesAsync(ct);
        // What came in may be the payment, or the purchases that an earlier one was for.
        // A payment can have waited on its card for the account it came from.
        await settler.SettleCertainAsync([.. accounts.Keys], first.AddDays(-WaitingDays), last.AddDays(PaymentSettler.Days), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Whether a rule or a person said what it was for. What the bank's word sorted may be a transfer all the same.</summary>
    internal static bool IsSorted(TransactionEntity row) => row.CategoryId is not null && row.CategorisedBy != CategorySource.Bank;

    /// <summary>
    /// Links the sides that were waiting to what has arrived for them, where each is the only one that fits the other within three days, or
    /// failing that within ten. Nothing else on that account may fit in the whole ten days, unless it is as clearly another waiting side's, and what has a
    /// category or looks like a refund is left for a person. Returns everything that fits a side that was waiting, linked or not.
    /// </summary>
    private async Task<HashSet<Guid>> CompleteAsync(
        HashSet<Guid> fresh, DateOnly first, DateOnly last, HashSet<Guid> suggested, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var withTransactions = accounts.Values.Where(a => a.Source == BalanceSource.Transactions && a.ClosedOn == null).Select(a => a.Id).ToArray();
        // Far enough to see every other side that what fits a new one could belong to.
        var (from, to) = (first.AddDays(-2 * WaitingDays), last.AddDays(2 * WaitingDays));
        var waiting = await db.Transactions
            .Where(t => t.TransferAccountId != null && withTransactions.Contains(t.AccountId) && t.Date >= from && t.Date <= to)
            .ToListAsync(ct);
        if (waiting.Count == 0) return [];

        var amounts = waiting.Select(w => -w.AmountCents).Distinct().ToArray();
        (from, to) = (waiting.Min(w => w.Date).AddDays(-WaitingDays), waiting.Max(w => w.Date).AddDays(WaitingDays));
        var free = await db.Transactions
            .Where(t => withTransactions.Contains(t.AccountId) && amounts.Contains(t.AmountCents) && t.Date >= from && t.Date <= to
                && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.CategorisedBy != CategorySource.Person && t.LinkedBy != LinkSource.Undone)
            .ToListAsync(ct);
        var pairs = waiting.SelectMany(w => free
            .Where(t => t.AmountCents == -w.AmountCents && t.AccountId != w.AccountId && Math.Abs(t.Date.DayNumber - w.Date.DayNumber) is var days
                // Where Prospera marked it, the money may have gone to another account after all.
                && (t.AccountId == w.TransferAccountId ? days <= WaitingDays : w.LinkedBy == LinkSource.Prospera && days <= TransferMatcher.MaxDaysApart))
            .Select(t => (Waiting: w, Arrived: t))).ToList();
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, pairs.Select(p => p.Arrived), ct);
        // A pair as near as any transfer's sides are comes first: a payment the same as last week's isn't in doubt because of it.
        foreach (var reach in new[] { TransferMatcher.MaxDaysApart, WaitingDays })
        {
            var near = pairs.Where(p => p.Waiting.TransferId is null && p.Arrived.TransferId is null && Math.Abs(p.Arrived.Date.DayNumber - p.Waiting.Date.DayNumber) <= reach).ToList();
            var uses = near.SelectMany(p => new[] { p.Waiting.Id, p.Arrived.Id }).CountBy(id => id).ToDictionary();
            foreach (var (side, arrived) in near)
            {
                if (arrived.AccountId != side.TransferAccountId || uses[side.Id] > 1 || uses[arrived.Id] > 1 || suggested.Contains(arrived.Id) || !(fresh.Contains(side.Id) || fresh.Contains(arrived.Id))) continue;
                if (IsSorted(arrived) || refunds.Contains(arrived.Id) || HasAnother(side, arrived)) continue;
                Complete(side, arrived);
            }
        }

        return [.. pairs.SelectMany(p => new[] { p.Waiting.Id, p.Arrived.Id })];

        // The payment may be the further one, and the nearer a refund. What is close to another waiting side is that one's.
        bool HasAnother(TransactionEntity side, TransactionEntity arrived) =>
            pairs.Where(p => p.Waiting.Id == side.Id && p.Arrived.Id != arrived.Id && p.Arrived.AccountId == arrived.AccountId)
                .Any(p => !pairs.Exists(o => o.Arrived.Id == p.Arrived.Id && o.Waiting.Id != side.Id && Math.Abs(o.Arrived.Date.DayNumber - o.Waiting.Date.DayNumber) <= TransferMatcher.MaxDaysApart));

        void Complete(TransactionEntity side, TransactionEntity arrived)
        {
            var reason = $"it was waited for since {Day(side.Date)}";
            var id = Guid.CreateVersion7();
            // The side that was waiting keeps who said it was a transfer, and why.
            (side.TransferId, side.TransferAccountId) = (id, null);
            (arrived.TransferId, arrived.LinkedBy, arrived.LinkedReason) = (id, LinkSource.Prospera, reason);
            linked.AddRange([side, arrived]);
            waited.Add(side.Id);
            var (outgoing, incoming) = side.AmountCents < 0 ? (side, arrived) : (arrived, side);
            Record(id, outgoing, incoming, accounts, reason);
        }
    }

    private async Task LinkCertainAsync(IReadOnlyList<Suggestion> suggestions, HashSet<Guid> fresh, HashSet<Guid> fits, IReadOnlyDictionary<Guid, Paid> paid,
        IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var clear = suggestions.Where(s => s.Unambiguous && (fresh.Contains(s.OutId) || fresh.Contains(s.InId)) && !fits.Contains(s.OutId) && !fits.Contains(s.InId)).ToList();
        if (clear.Count == 0) return;
        var ids = clear.SelectMany(s => new[] { s.OutId, s.InId }).ToArray();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var pairs = clear.Select(s => (Out: rows[s.OutId], In: rows[s.InId]))
            .Where(p => new[] { p.Out, p.In }.All(t => !IsSorted(t) && t.LinkedBy != LinkSource.Undone && !t.IsSplit)).ToList();
        if (pairs.Count == 0) return;
        var before = await LinkedByPeopleAsync([.. pairs.Select(p => p.Out.AccountId).Distinct()], ct);
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, pairs.Select(p => p.In), ct);

        foreach (var (outgoing, incoming) in pairs)
        {
            string reason;
            // Both have to be the two sides of one date. The other side is found by its amount, which a refund can have too.
            if (paid.TryGetValue(outgoing.Id, out var due) && paid.GetValueOrDefault(incoming.Id) == due && !refunds.Contains(incoming.Id) && due.From == outgoing.AccountId && due.To == incoming.AccountId) reason = $"pays {due.Item}, due {Day(due.Due)}";
            else if (before.TryGetValue((outgoing.AccountId, incoming.AccountId, Words(outgoing.MatchText), Words(incoming.MatchText)), out var last)) reason = $"as on {Day(last)}";
            else continue;

            var id = Guid.CreateVersion7();
            foreach (var row in new[] { outgoing, incoming }) (row.TransferId, row.LinkedBy, row.LinkedReason) = (id, LinkSource.Prospera, Short(reason));
            linked.AddRange([outgoing, incoming]);

            Record(id, outgoing, incoming, accounts, reason);
        }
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
            (row.TransferAccountId, row.LinkedBy, row.LinkedReason) = (other, LinkSource.Prospera, Short(reason));
            linked.Add(row);
            changes.Record(RecordTypes.Transaction, row.Id, "marked", [new("transfer_account", null, target.Name), new("by", null, Name), new("reason", null, reason)]);
        }
    }

    /// <summary>Whether a transaction has a recurring transfer's words, and an amount it could have, from either of its accounts.</summary>
    private static bool CouldPay(RecurringItemEntity item, TransactionEntity row)
    {
        var sign = item.AccountId == row.AccountId ? 1 : -1;
        return OccurrenceMatcher.Recognises(
            RecurringOccurrences.ToDue(item, row.Date) with { AccountId = row.AccountId, OtherAccountId = null, PlannedCents = sign * item.AmountOn(row.Date).AmountCents },
            new(row.Id, row.AccountId, row.Date, row.AmountCents, row.MatchText));
    }

    /// <summary>A recurring transfer's date that a transaction pays. Money goes from <paramref name="From"/> to <paramref name="To"/>.</summary>
    private sealed record Paid(string Item, string MatchText, DateOnly Due, Guid From, Guid To);

    private async Task<IReadOnlyDictionary<Guid, Paid>> PaidTransfersAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Paid>();
        var reach = OccurrenceMatcher.LoanDaysBefore + OccurrenceMatcher.DaysAfter;
        foreach (var (item, occurrence) in await occurrences.EnteredBetweenAsync(first.AddDays(-reach), last.AddDays(reach), ct))
        {
            if (item.Kind != RecurringKind.Transfer || item.OtherAccountId is not { } other || occurrence.State != OccurrenceState.Paid) continue;
            var (from, to) = item.AmountOn(occurrence.Due).AmountCents < 0 ? (item.AccountId, other) : (other, item.AccountId);
            var due = new Paid(item.Name, item.MatchText, occurrence.Due, from, to);
            foreach (var id in new[] { occurrence.TransactionId, occurrence.Other?.Id }.OfType<Guid>()) found.TryAdd(id, due);
        }

        return found;
    }

    /// <summary>The last date a person linked two accounts with each pair of words.</summary>
    private async Task<Dictionary<(Guid, Guid, string, string), DateOnly>> LinkedByPeopleAsync(Guid[] payers, CancellationToken ct)
    {
        var rows = await (from o in db.Transactions.Where(t => payers.Contains(t.AccountId) && t.TransferId != null && t.AmountCents < 0)
                          join i in db.Transactions on o.TransferId equals i.TransferId
                          where i.Id != o.Id && (o.LinkedBy == LinkSource.None || o.LinkedBy == LinkSource.Person || i.LinkedBy == LinkSource.None || i.LinkedBy == LinkSource.Person)
                          select new { From = o.AccountId, To = i.AccountId, Out = o.MatchText, In = i.MatchText, o.Date }).ToListAsync(ct);
        return rows.GroupBy(r => (r.From, r.To, Words(r.Out), Words(r.In))).ToDictionary(g => g.Key, g => g.Max(r => r.Date));
    }

    private void Record(Guid id, TransactionEntity outgoing, TransactionEntity incoming, IReadOnlyDictionary<Guid, AccountEntity> accounts, string reason) =>
        changes.Record(RecordTypes.Transfer, id, "linked",
            [.. FieldChange.Between([], TransferLinks.Describe(outgoing, incoming, accounts)), new("by", null, Name), new("reason", null, reason)]);

    /// <summary>A description's words, its numbers aside: a reference number differs each time.</summary>
    internal static string Words(string matchText) => Spaces().Replace(Digits().Replace(matchText, " "), " ").Trim();

    private static string Short(string reason) => reason.Length <= TransactionEntity.ReasonMax ? reason : reason[..TransactionEntity.ReasonMax];

    private static string Day(DateOnly date) => date.ToString("d MMM", CultureInfo.InvariantCulture);

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
