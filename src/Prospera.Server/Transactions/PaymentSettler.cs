using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Data;

namespace Prospera.Server.Transactions;

/// <summary>A payment that reached a card from an account of another budget.</summary>
/// <param name="Row">Its transaction on the card.</param>
/// <param name="From">The account it came from.</param>
/// <param name="Payer">The budget of that account.</param>
public sealed record CardPaymentRow(TransactionEntity Row, Guid From, Guid Payer);

/// <summary>A purchase or refund a payment could be for.</summary>
public sealed record SettleCandidate(TransactionEntity Row, FitCandidate Fit);

/// <summary>
/// Finds which purchases a payment to a card was for, and says so on them. It is only a label: they then count for the budget that paid. It moves no money
/// and changes no amount. The card's account must be locked for anything that changes one, so a purchase is never settled twice.
/// </summary>
public sealed class PaymentSettler(ProsperaDbContext db, ChangeRecorder changes, BudgetLines lines)
{
    /// <summary>How many days before a payment its purchases are looked for.</summary>
    public const int Days = 14;
    /// <summary>The same when a person asks for older ones, and how many days after it.</summary>
    public const int OlderDays = 60, LaterDays = 3;

    /// <summary>
    /// Settles the household's payments on these cards between two dates that only one set of purchases comes to. Not when the search wasn't finished, or when a
    /// person undid it or said what it was for. Not either when it paid back exactly all that was owed and that isn't what the set is: then it was for that, and
    /// what fits does so by chance. What one person pays off the other's card is only ever suggested: it can as well be for the household.
    /// </summary>
    public async Task SettleCertainAsync(IReadOnlyCollection<Guid> accountIds, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var sharing = await lines.SharingAsync(ct);
        if (!sharing.IsOn) return;
        var payments = await PaymentsAsync(sharing, db.Transactions.Where(t => accountIds.Contains(t.AccountId) && t.Date >= first && t.Date <= last && t.Settling == Settling.None), ct);
        Owing? owing = null;
        foreach (var payment in payments.Where(p => p.Payer == BudgetEntity.JointId).OrderBy(p => p.Row.Date).ThenBy(p => p.Row.Id))
        {
            var candidates = await CandidatesAsync(sharing, payment, older: false, ct);
            if (PaymentFits.Find(payment.Row.AmountCents, [.. candidates.Select(c => c.Fit)]).Only is not { } only) continue;
            if (!only.All(f => f.AlreadyTheirs))
            {
                owing ??= await lines.OwingAsync(sharing, payments.Max(p => p.Row.Date), ct);
                if (owing.PaidBack(payment.Row.Id) == payment.Row.AmountCents && owing.Owes(payment.Payer, sharing.BudgetByAccount[payment.Row.AccountId], payment.Row.Date) == 0) continue;
            }

            var chosen = only.Select(f => f.Id).ToHashSet();
            Settle(payment, [.. candidates.Where(c => chosen.Contains(c.Row.Id)).Select(c => c.Row)], Settling.Prospera);
            await db.SaveChangesAsync(ct);
            // Its purchases are owed for now, which the next payment may be for.
            owing = null;
        }
    }

    /// <summary>
    /// Which of these transactions are payments to one person's card from another budget's account, since shared spending started. What a person pays off a
    /// joint card is a contribution, and says nothing about whom its purchases were for.
    /// </summary>
    public async Task<IReadOnlyList<CardPaymentRow>> PaymentsAsync(Sharing sharing, IQueryable<TransactionEntity> among, CancellationToken ct)
    {
        if (sharing.From is not { } start) return [];
        var inBudgets = sharing.BudgetByAccount.Keys.ToArray();
        var cards = await db.Accounts.Where(a => a.Kind == AccountKind.CreditCard && a.ClosedOn == null && inBudgets.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        var rows = await among.Where(t => cards.Contains(t.AccountId) && t.AmountCents > 0 && t.Date >= start && (t.TransferId != null || t.TransferAccountId != null)).ToListAsync(ct);
        var froms = await FromAsync(db, rows, ct);
        return [.. rows.Where(r => froms.TryGetValue(r.Id, out var from) && sharing.BudgetByAccount.TryGetValue(from, out var payer) && payer != sharing.BudgetByAccount[r.AccountId] && sharing.BudgetByAccount[r.AccountId] != BudgetEntity.JointId)
            .Select(r => new CardPaymentRow(r, froms[r.Id], sharing.BudgetByAccount[froms[r.Id]]))];
    }

    /// <summary>What a payment could be for: what was bought or refunded on its card shortly before it, isn't settled, and nobody said was for someone else.</summary>
    public async Task<IReadOnlyList<SettleCandidate>> CandidatesAsync(Sharing sharing, CardPaymentRow payment, bool older, CancellationToken ct)
    {
        var (card, from, to) = (payment.Row.AccountId, payment.Row.Date.AddDays(older ? -OlderDays : -Days), payment.Row.Date.AddDays(older ? LaterDays : 0));
        var rows = await db.Transactions.Where(t => t.AccountId == card && t.Date >= from && t.Date <= to && t.SettledBy == null && t.TransferId == null && t.TransferAccountId == null)
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        return [.. (await FitsOfAsync(sharing, rows, payment.Payer, ct)).Where(c => c.Fit.Cents != 0)];
    }

    /// <summary>The purchases that payments settled.</summary>
    public async Task<ILookup<Guid, SettleCandidate>> SettledAsync(Sharing sharing, IReadOnlyCollection<CardPaymentRow> payments, CancellationToken ct)
    {
        var ids = payments.Select(p => p.Row.Id).ToArray();
        var rows = await db.Transactions.AsNoTracking().Where(t => t.SettledBy != null && ids.Contains(t.SettledBy.Value)).OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        var found = new List<(Guid Payment, SettleCandidate Purchase)>();
        foreach (var payment in payments)
        {
            found.AddRange((await FitsOfAsync(sharing, [.. rows.Where(r => r.SettledBy == payment.Row.Id)], payment.Payer, ct)).Select(c => (payment.Row.Id, c)));
        }

        return found.ToLookup(f => f.Payment, f => f.Purchase);
    }

    private async Task<IReadOnlyList<SettleCandidate>> FitsOfAsync(Sharing sharing, List<TransactionEntity> rows, Guid payer, CancellationToken ct)
    {
        var income = (await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var ids = rows.Where(r => r.IsSplit).Select(r => r.Id).ToArray();
        var parts = (ids.Length == 0 ? [] : await db.TransactionSplits.AsNoTracking().Where(s => ids.Contains(s.TransactionId)).ToListAsync(ct)).ToLookup(s => s.TransactionId);
        return [.. rows.Select(row =>
        {
            var said = row.ForChosenBy == ForSource.Person ? row.ForBudgetId : null;
            var whole = row.IsSplit ? [.. parts[row.Id].Select(p => (p.AmountCents, Category: (Guid?)p.CategoryId, Said: p.ForBudgetId ?? said))] : new[] { (row.AmountCents, Category: row.CategoryId, Said: said) };
            var could = whole.Where(p => !(p.Category is { } id && income.Contains(id)) && (p.Said is null || p.Said == payer)).ToList();
            // Whom it would be for without a payment's word.
            var theirs = could.Count > 0 && could.TrueForAll(p => sharing.Resolve(row.AccountId, p.Category, p.Said ?? row.ForBudgetId, row.Date).Budget == payer);
            return new SettleCandidate(row, new(row.Id, row.Date, -could.Sum(p => p.AmountCents), theirs));
        })];
    }

    /// <summary>Says which purchases a payment was for: none when it wasn't for particular ones.</summary>
    public void Settle(CardPaymentRow payment, IReadOnlyList<TransactionEntity> purchases, Settling how)
    {
        foreach (var row in purchases) (row.SettledBy, row.SettledFor) = (payment.Row.Id, payment.Payer);
        payment.Row.Settling = how;
        Record(changes, payment.Row, how == Settling.Left ? "settled_none" : "settled", purchases.Count, how == Settling.Prospera);
    }

    /// <summary>Takes back what a payment was for.</summary>
    /// <param name="undone">A person did, so Prospera doesn't choose for it again.</param>
    public static async Task ReleaseAsync(ProsperaDbContext db, ChangeRecorder changes, TransactionEntity payment, bool undone, CancellationToken ct)
    {
        var purchases = await db.Transactions.Where(t => t.SettledBy == payment.Id).ToListAsync(ct);
        foreach (var row in purchases) (row.SettledBy, row.SettledFor) = (null, null);
        if (purchases.Count > 0 || (undone && payment.Settling == Settling.Left)) Record(changes, payment, "settling_undone", purchases.Count, false);
        payment.Settling = undone ? Settling.Undone : Settling.None;
    }

    /// <summary>
    /// Takes back what no longer holds because these transactions changed: what they settled when they are payments, and everything their payment settled when they
    /// are purchases of it. For those that are deleted, unlinked, or are transfers after all.
    /// </summary>
    public static async Task DissolveAsync(ProsperaDbContext db, ChangeRecorder changes, IReadOnlyCollection<TransactionEntity> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.Settling != Settling.None).Select(r => r.Id).Concat(rows.Select(r => r.SettledBy).OfType<Guid>()).Distinct().ToArray();
        if (ids.Length == 0) return;
        foreach (var payment in await db.Transactions.Where(t => ids.Contains(t.Id)).ToListAsync(ct)) await ReleaseAsync(db, changes, payment, undone: false, ct);
    }

    /// <summary>The date and the paying account of the payments that settled some transactions, by the payment's id.</summary>
    public static async Task<IReadOnlyDictionary<Guid, (DateOnly On, Guid From)>> PaymentsOfAsync(ProsperaDbContext db, IEnumerable<TransactionEntity> purchases, CancellationToken ct)
    {
        var ids = purchases.Select(p => p.SettledBy).OfType<Guid>().Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, (DateOnly, Guid)>();
        var rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        var froms = await FromAsync(db, rows, ct);
        return rows.Where(r => froms.ContainsKey(r.Id)).ToDictionary(r => r.Id, r => (r.Date, froms[r.Id]));
    }

    /// <summary>The account at the other end of each transfer.</summary>
    private static async Task<Dictionary<Guid, Guid>> FromAsync(ProsperaDbContext db, IReadOnlyCollection<TransactionEntity> rows, CancellationToken ct)
    {
        var froms = rows.Where(r => r.TransferAccountId is not null).ToDictionary(r => r.Id, r => r.TransferAccountId!.Value);
        var transfers = rows.Where(r => r.TransferId is not null).Select(r => r.TransferId!.Value).ToArray();
        if (transfers.Length == 0) return froms;
        var sides = (await db.Transactions.Where(t => t.TransferId != null && transfers.Contains(t.TransferId.Value)).Select(t => new { t.Id, t.TransferId, t.AccountId }).ToListAsync(ct)).ToLookup(t => t.TransferId);
        foreach (var row in rows.Where(r => r.TransferId is not null))
        {
            if (sides[row.TransferId].FirstOrDefault(s => s.Id != row.Id) is { } other) froms[row.Id] = other.AccountId;
        }

        return froms;
    }

    private static void Record(ChangeRecorder changes, TransactionEntity payment, string action, int count, bool byProspera)
    {
        var number = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        FieldChange[] about = [new("amount_cents", null, RecordedField.Cents("", payment.AmountCents).Value), new("count", null, number)];
        changes.Record(RecordTypes.Transaction, payment.Id, action, byProspera
            ? [.. about, new("by", null, PaymentLinker.Name), new("reason", null, count == 1 ? $"the only purchase in {Days} days of that amount" : $"the only {number} purchases in {Days} days that come to it")] : about);
    }
}
