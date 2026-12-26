using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Recurring;

namespace Prospera.Server.Transactions;

/// <summary>
/// What Prospera links by itself when transactions arrive, and only when it is certain: a side that was waiting for this one, a
/// pair there is other evidence for, and a recurring transfer whose other side isn't here yet. Each is written down with why,
/// shown, and undone in one tap. It moves no money and changes no amount.
/// </summary>
public sealed partial class PaymentLinker(ProsperaDbContext db, ChangeRecorder changes, RecurringOccurrences occurrences)
{
    /// <summary>How long after, or before, a side that is waiting the other side's date may be.</summary>
    public const int WaitingDays = 10;
    /// <summary>How the change record names it.</summary>
    public const string Name = "Prospera";

    /// <summary>
    /// Links what the transactions just added make certain. Its own database transaction, after theirs is saved, with every
    /// account locked, so that two at once take turns. Who added them must be known already.
    /// </summary>
    public async Task LinkAsync(IReadOnlyCollection<Guid> added, CancellationToken ct)
    {
        if (added.Count == 0) return;
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync(await db.Accounts.Select(a => a.Id).ToListAsync(ct), ct);
        var fresh = added.ToHashSet();
        var newRows = await db.Transactions.Where(t => added.Contains(t.Id)).Select(t => new { t.Id, t.Date, t.AccountId }).ToListAsync(ct);
        if (newRows.Count == 0) return;

        var suggestions = TransferMatcher.Suggest(await TransferCandidates.FreeAsync(db, ct));
        var suggested = suggestions.SelectMany(s => new[] { s.OutId, s.InId }).ToHashSet();
        var taken = await CompleteAsync(fresh, [.. newRows.Select(r => r.AccountId).Distinct()], suggested, accounts, ct);

        var paid = await PaidTransfersAsync(newRows.Min(r => r.Date), newRows.Max(r => r.Date), ct);
        await LinkCertainAsync(suggestions, fresh, taken, paid, accounts, ct);
        await db.SaveChangesAsync(ct);
        await MarkRecurringAsync(added, suggested, paid, accounts, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Links the sides that were waiting to what has arrived for them. Returns the transactions used.</summary>
    private async Task<HashSet<Guid>> CompleteAsync(
        HashSet<Guid> fresh, Guid[] freshAccounts, HashSet<Guid> suggested, IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var withTransactions = accounts.Values.Where(a => a.Source == BalanceSource.Transactions && a.ClosedOn == null).Select(a => a.Id).ToArray();
        var ids = fresh.ToArray();
        var waiting = await db.Transactions
            .Where(t => t.TransferAccountId != null && withTransactions.Contains(t.TransferAccountId.Value) && withTransactions.Contains(t.AccountId)
                && (freshAccounts.Contains(t.TransferAccountId.Value) || ids.Contains(t.Id)))
            .ToListAsync(ct);
        var taken = new HashSet<Guid>();
        if (waiting.Count == 0) return taken;

        var targets = waiting.Select(w => w.TransferAccountId!.Value).Distinct().ToArray();
        var amounts = waiting.Select(w => -w.AmountCents).Distinct().ToArray();
        var (from, to) = (waiting.Min(w => w.Date).AddDays(-WaitingDays), waiting.Max(w => w.Date).AddDays(WaitingDays));
        var found = (await db.Transactions
                .Where(t => targets.Contains(t.AccountId) && amounts.Contains(t.AmountCents) && t.Date >= from && t.Date <= to
                    && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.CategorisedBy != CategorySource.Person && t.LinkedBy != LinkSource.Undone)
                .ToListAsync(ct))
            .Where(t => !suggested.Contains(t.Id)).ToList();

        var nearest = new List<(TransactionEntity Waiting, TransactionEntity Arrived, int Days)>();
        foreach (var side in waiting)
        {
            var fits = found.Where(t => t.AccountId == side.TransferAccountId && t.AmountCents == -side.AmountCents && (fresh.Contains(t.Id) || fresh.Contains(side.Id)))
                .Select(t => (Row: t, Days: Math.Abs(t.Date.DayNumber - side.Date.DayNumber))).Where(f => f.Days <= WaitingDays).OrderBy(f => f.Days).Take(2).ToList();
            // Two as near as each other: a person chooses.
            if (fits.Count == 1 || fits.Count == 2 && fits[0].Days < fits[1].Days) nearest.Add((side, fits[0].Row, fits[0].Days));
        }

        foreach (var (side, arrived, _) in nearest.OrderBy(n => n.Days).ThenBy(n => n.Waiting.Date).ThenBy(n => n.Waiting.Id))
        {
            if (!taken.Add(arrived.Id)) continue;
            taken.Add(side.Id);
            var reason = $"it was waited for since {Day(side.Date)}";
            var id = Guid.CreateVersion7();
            // The side that was waiting keeps who said it was a transfer, and why.
            (side.TransferId, side.TransferAccountId) = (id, null);
            (arrived.TransferId, arrived.LinkedBy, arrived.LinkedReason, arrived.CategoryId, arrived.CategorisedBy) = (id, LinkSource.Prospera, reason, null, CategorySource.None);
            var (outgoing, incoming) = side.AmountCents < 0 ? (side, arrived) : (arrived, side);
            Record(id, outgoing, incoming, accounts, reason);
        }

        return taken;
    }

    private async Task LinkCertainAsync(IReadOnlyList<Suggestion> suggestions, HashSet<Guid> fresh, HashSet<Guid> taken, IReadOnlyDictionary<Guid, Paid> paid,
        IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var clear = suggestions.Where(s => s.Unambiguous && (fresh.Contains(s.OutId) || fresh.Contains(s.InId)) && !taken.Contains(s.OutId) && !taken.Contains(s.InId)).ToList();
        if (clear.Count == 0) return;
        var ids = clear.SelectMany(s => new[] { s.OutId, s.InId }).ToArray();
        var rows = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var pairs = clear.Select(s => (Out: rows[s.OutId], In: rows[s.InId]))
            .Where(p => new[] { p.Out, p.In }.All(t => t.CategorisedBy != CategorySource.Person && t.LinkedBy != LinkSource.Undone && !t.IsSplit)).ToList();
        if (pairs.Count == 0) return;
        var before = await LinkedByPeopleAsync([.. pairs.Select(p => p.Out.AccountId).Distinct()], ct);

        foreach (var (outgoing, incoming) in pairs)
        {
            string reason;
            var due = paid.GetValueOrDefault(outgoing.Id) ?? paid.GetValueOrDefault(incoming.Id);
            if (due is not null && due.From == outgoing.AccountId && due.To == incoming.AccountId) reason = $"pays {due.Item}, due {Day(due.Due)}";
            else if (before.TryGetValue((outgoing.AccountId, incoming.AccountId, Words(outgoing.MatchText), Words(incoming.MatchText)), out var last)) reason = $"as on {Day(last)}";
            else continue;

            var id = Guid.CreateVersion7();
            foreach (var row in new[] { outgoing, incoming })
            {
                (row.TransferId, row.LinkedBy, row.LinkedReason, row.CategoryId, row.CategorisedBy) = (id, LinkSource.Prospera, Short(reason), null, CategorySource.None);
            }

            Record(id, outgoing, incoming, accounts, reason);
        }
    }

    /// <summary>Marks what pays a recurring transfer, and whose other side isn't here, as waiting for it.</summary>
    private async Task MarkRecurringAsync(IReadOnlyCollection<Guid> added, HashSet<Guid> suggested, IReadOnlyDictionary<Guid, Paid> paid,
        IReadOnlyDictionary<Guid, AccountEntity> accounts, CancellationToken ct)
    {
        var ids = added.Where(id => paid.ContainsKey(id) && !suggested.Contains(id)).ToArray();
        if (ids.Length == 0) return;
        var rows = await db.Transactions
            .Where(t => ids.Contains(t.Id) && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit && t.CategoryId == null && t.LinkedBy != LinkSource.Undone)
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        foreach (var row in rows)
        {
            var due = paid[row.Id];
            // The bank's words say it, not the amount alone.
            if (!row.MatchText.Contains(due.MatchText, StringComparison.Ordinal)) continue;
            var other = row.AccountId == due.From ? due.To : due.From;
            if (!accounts.TryGetValue(other, out var target) || target.ClosedOn is not null) continue;
            var reason = $"pays {due.Item}, due {Day(due.Due)}";
            (row.TransferAccountId, row.LinkedBy, row.LinkedReason) = (other, LinkSource.Prospera, Short(reason));
            changes.Record(RecordTypes.Transaction, row.Id, "marked", [new("transfer_account", null, target.Name), new("by", null, Name), new("reason", null, reason)]);
        }
    }

    /// <summary>A recurring transfer's date that a transaction pays. Money goes from <paramref name="From"/> to <paramref name="To"/>.</summary>
    private sealed record Paid(string Item, string MatchText, DateOnly Due, Guid From, Guid To);

    private async Task<IReadOnlyDictionary<Guid, Paid>> PaidTransfersAsync(DateOnly first, DateOnly last, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Paid>();
        var reach = OccurrenceMatcher.LoanDaysBefore + OccurrenceMatcher.DaysAfter;
        foreach (var (item, occurrence) in await occurrences.BetweenAsync(first.AddDays(-reach), last.AddDays(reach), ct))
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
