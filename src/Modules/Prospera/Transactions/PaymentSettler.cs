using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;

namespace Prospera.Server.Transactions;

/// <summary>A payment that reached a card from an account of another budget.</summary>
/// <param name="Row">Its transaction on the card.</param>
/// <param name="From">The account it came from.</param>
/// <param name="Payer">The budget of that account.</param>
public sealed record CardPaymentRow(TransactionEntity Row, Guid From, Guid Payer);

/// <summary>A purchase or refund a payment could be for.</summary>
/// <param name="Unsure">Money that came in and that nothing says is a refund: it may be another payment that nobody linked yet.</param>
public sealed record SettleCandidate(TransactionEntity Row, FitCandidate Fit, bool Unsure = false);

/// <summary>What a payment could be for.</summary>
/// <param name="Cut">Whether the days it is looked for in reach back to before shared spending started, and something was bought then.</param>
public sealed record SettleSearch(IReadOnlyList<SettleCandidate> Candidates, bool Cut)
{
    /// <summary>The sets of them that come to it.</summary>
    public FoundFits FitsOf(CardPaymentRow payment) => PaymentFits.Find(payment.Row.AmountCents, [.. Candidates.Select(c => c.Fit)]);
}

/// <summary>Why Prospera asks about the one set it found instead of settling it.</summary>
public enum SettleDoubt { None, BetweenPeople, Undone, NotAllSearched, UnsureRefund, BeforeStart, RoundAmount, Chance, WasOwed }

/// <summary>
/// Finds which purchases a payment to a card was for, and says so on them. It is only a label: they then count for the budget that paid. It moves no money
/// and changes no amount. The card's account must be locked for anything that changes one, so a purchase is never settled twice.
/// </summary>
public sealed class PaymentSettler(ProsperaDbContext db, ChangeRecorder changes, BudgetLines lines, HouseholdClock clock, HomeChoices home, RecurringOccurrences occurrences)
{
    /// <summary>A payment of a whole number of these is more often something off the card than a sum.</summary>
    private const long RoundCents = 10_00;

    /// <summary>
    /// Settles the household's payments on these cards between two dates that one set of purchases comes to, when nothing speaks against it
    /// (<see cref="DoubtOf"/>). Not when a person undid it or said what it was for, nor before the household reaches its date: its purchases would count for
    /// the budget that paid before the payment did. What arrives next has it looked at again.
    /// </summary>
    public async Task SettleCertainAsync(IReadOnlyCollection<Guid> accountIds, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var sharing = await lines.SharingAsync(ct);
        if (!sharing.IsOn) return;
        if (clock.Today() is var today && last > today) last = today;
        var rules = TransferRules.ByItself(home);
        // What was owed goes by more of them than what is looked for does.
        TransferRules[] owedBy = [.. new[] { TransferRules.Usually, TransferRules.Of(home) }.Distinct()];
        var payments = await OpenAsync(db.Transactions.Where(t => accountIds.Contains(t.AccountId) && t.Date >= first && t.Date <= last));
        if (payments.Count == 0) return;
        // By the usual days first, and then by the home's: a purchase that only one of them reaches may be what it was for.
        var searches = new List<Func<CardPaymentRow, SettleSearch>>();
        foreach (var days in rules.Each.Select(r => r.SettleDays).Distinct()) searches.Add(await SearchAsync(sharing, payments, days, 0, ct));
        var owing = new Dictionary<TransferRules, Owing>();
        // Whose cards have one that would usually be settled and is asked about: what it was for is then open, and so is what the others were for.
        var held = new HashSet<Guid>();
        if (owedBy.Length > 1 || PaymentMatch.ByItself(home).Each.Count > 1) await HoldAsync();
        foreach (var payment in payments)
        {
            var whose = sharing.BudgetByAccount[payment.Row.AccountId];
            var ways = searches.ConvertAll(search => (Found: search(payment), Only: Certain(payment, search(payment))));
            var (found, only) = ways[0];
            if (only is null || held.Contains(whose)) continue;
            var chosen = only.Select(f => f.Id).ToHashSet();
            if (!ways.TrueForAll(w => w.Only is { } other && chosen.SetEquals(other.Select(f => f.Id))))
            {
                held.Add(whose);
                continue;
            }

            if (await WasOwedAsync(payment, only, TransferRules.Usually)) continue;
            if (await WasOwedAsync(payment, only, owedBy[^1]))
            {
                held.Add(whose);
                continue;
            }

            Settle(payment, [.. found.Candidates.Where(c => chosen.Contains(c.Row.Id)).Select(c => c.Row)], Settling.Prospera);
            await db.SaveChangesAsync(ct);
            // Its purchases are owed for now, which the next payment may be for.
            owing.Clear();
        }

        async Task<List<CardPaymentRow>> OpenAsync(IQueryable<TransactionEntity> among) =>
            [.. (await PaymentsAsync(sharing, among.Where(t => t.Settling == Settling.None), ct, owedBy)).Where(p => p.Payer == BudgetEntity.JointId).OrderBy(p => p.Row.Date).ThenBy(p => p.Row.Id)];

        async Task<bool> WasOwedAsync(CardPaymentRow payment, IReadOnlyList<FitCandidate> only, TransferRules by)
        {
            if (only.All(f => f.AlreadyTheirs)) return false;
            if (!owing.TryGetValue(by, out var owed)) owing[by] = owed = await lines.OwingAsync(sharing, payments[^1].Row.Date, ct, by);
            return PaidWhatWasOwed(sharing, payment, owed);
        }

        // Those that an earlier run asked about hold the others back in this one too: on any card of the same person, as near as one purchase could be for either.
        async Task HoldAsync()
        {
            var (whose, looked) = (payments.Select(p => sharing.BudgetByAccount[p.Row.AccountId]).ToHashSet(), payments.Select(p => p.Row.Id).ToHashSet());
            // What may usually have been linked or marked between their accounts and another budget's would have paid for something, or paid back what was owed.
            var left = await LeftOpen.ReadAsync(db, occurrences, home, ct);
            foreach (var (one, other, on) in left.Pairs.Select(p => (p.Out.AccountId, p.In.AccountId, p.Out.Date > p.In.Date ? p.Out.Date : p.In.Date)).Concat(left.Unmarked.Select(u => (u.Row.AccountId, u.Other, u.Row.Date))))
            {
                if (on >= sharing.From && sharing.BudgetByAccount.TryGetValue(one, out var a) && sharing.BudgetByAccount.TryGetValue(other, out var b) && a != b) held.UnionWith([a, b]);
            }

            var theirs = sharing.BudgetByAccount.Where(a => whose.Contains(a.Value)).Select(a => a.Key).ToArray();
            var (from, to) = (first.AddDays(-rules.Wide.SettleDays), last.AddDays(rules.Wide.SettleDays));
            if (to > clock.Today()) to = clock.Today();
            var others = (await OpenAsync(db.Transactions.Where(t => theirs.Contains(t.AccountId) && t.Date >= from && t.Date <= to))).FindAll(p => !looked.Contains(p.Row.Id));
            if (others.Count == 0) return;
            var search = await SearchAsync(sharing, others, TransferRules.Usually.SettleDays, 0, ct);
            var owed = await lines.OwingAsync(sharing, others[^1].Row.Date, ct, TransferRules.Usually);
            foreach (var other in others)
            {
                if (Certain(other, search(other)) is { } only && (only.All(f => f.AlreadyTheirs) || !PaidWhatWasOwed(sharing, other, owed))) held.Add(sharing.BudgetByAccount[other.Row.AccountId]);
            }
        }
    }

    /// <summary>The one set of purchases that a payment was for, when nothing speaks against it.</summary>
    private static IReadOnlyList<FitCandidate>? Certain(CardPaymentRow payment, SettleSearch found) =>
        found.FitsOf(payment) is { Only: { } only } fits && DoubtOf(payment, found, fits) == SettleDoubt.None ? only : null;

    /// <summary>
    /// What speaks against the one set that was found, before looking at what was owed: a wrong one settled by itself is worse than one to confirm.
    /// </summary>
    public static SettleDoubt DoubtOf(CardPaymentRow payment, SettleSearch search, FoundFits fits)
    {
        if (payment.Payer != BudgetEntity.JointId) return SettleDoubt.BetweenPeople;
        if (payment.Row.Settling == Settling.Undone) return SettleDoubt.Undone;
        if (!fits.Finished) return SettleDoubt.NotAllSearched;
        var ids = fits.Sets.SelectMany(s => s).Select(f => f.Id).ToHashSet();
        if (search.Candidates.Any(c => c.Unsure && ids.Contains(c.Row.Id))) return SettleDoubt.UnsureRefund;
        if (search.Cut) return SettleDoubt.BeforeStart;
        if (payment.Row.AmountCents % RoundCents == 0) return SettleDoubt.RoundAmount;
        return fits.Unlikely ? SettleDoubt.None : SettleDoubt.Chance;
    }

    /// <summary>Whether a payment paid back exactly all that was owed. Then it was for that, and a set that is something else fits by chance.</summary>
    public static bool PaidWhatWasOwed(Sharing sharing, CardPaymentRow payment, Owing owing) =>
        owing.PaidBack(payment.Row.Id) == payment.Row.AmountCents && owing.Owes(payment.Payer, sharing.BudgetByAccount[payment.Row.AccountId], payment.Row.Date) == 0;

    /// <summary>
    /// Which of these transactions are payments to one person's card from another budget's account, since shared spending started. What a person pays off a
    /// joint card is a contribution, and says nothing about whom its purchases were for. One that left before the start was for what was owed then, so it is
    /// only among them when what it was for is said already.
    /// </summary>
    /// <param name="sharing">How spending is shared.</param>
    /// <param name="among">The transactions.</param>
    /// <param name="ct">Stops it.</param>
    /// <param name="by">What makes two marked sides one transfer. One that left before the start by any of these did; null for what the home chose.</param>
    public async Task<IReadOnlyList<CardPaymentRow>> PaymentsAsync(Sharing sharing, IQueryable<TransactionEntity> among, CancellationToken ct, IReadOnlyList<TransferRules>? by = null)
    {
        if (sharing.From is not { } start) return [];
        var inBudgets = sharing.BudgetByAccount.Keys.ToArray();
        var cards = await db.Accounts.Where(a => a.Kind == AccountKind.CreditCard && a.ClosedOn == null && inBudgets.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        var rows = await among.Where(t => cards.Contains(t.AccountId) && t.AmountCents > 0 && (t.TransferId != null || t.TransferAccountId != null)
            && (t.Date >= start || db.Transactions.Any(p => p.SettledBy == t.Id && p.Date >= start))).ToListAsync(ct);
        if (rows.Exists(IsOpen))
        {
            var early = new HashSet<Guid>();
            foreach (var each in by ?? [TransferRules.Of(home)]) early.UnionWith((await lines.CrossingsAsync(sharing, ct, by: each)).Where(c => c.Date < start).SelectMany(c => c.In).Select(i => i.Id));
            rows.RemoveAll(r => IsOpen(r) && early.Contains(r.Id));
        }

        var froms = await FromAsync(db, rows, ct);
        return [.. rows.Where(r => froms.TryGetValue(r.Id, out var from) && sharing.BudgetByAccount.TryGetValue(from, out var payer) && payer != sharing.BudgetByAccount[r.AccountId] && sharing.BudgetByAccount[r.AccountId] != BudgetEntity.JointId)
            .Select(r => new CardPaymentRow(r, froms[r.Id], sharing.BudgetByAccount[froms[r.Id]]))];

        static bool IsOpen(TransactionEntity row) => row.Settling is Settling.None or Settling.Undone;
    }

    /// <summary>
    /// What each of some payments could be for: what was bought or refunded on its card shortly before it, isn't settled, and nobody said was for someone else.
    /// Nothing from before shared spending started, which stays whose card it was on whatever pays it. Read at once for all of them, however many.
    /// </summary>
    public Task<Func<CardPaymentRow, SettleSearch>> SearchAsync(Sharing sharing, IReadOnlyCollection<CardPaymentRow> payments, bool older, CancellationToken ct) =>
        TransferRules.Of(home) is var rules && older ? SearchAsync(sharing, payments, rules.OlderDays, rules.LaterDays, ct) : SearchAsync(sharing, payments, rules.SettleDays, 0, ct);

    private async Task<Func<CardPaymentRow, SettleSearch>> SearchAsync(Sharing sharing, IReadOnlyCollection<CardPaymentRow> payments, int before, int after, CancellationToken ct)
    {
        if (payments.Count == 0) return _ => new([], false);
        var cards = payments.Select(p => p.Row.AccountId).Distinct().ToArray();
        var (from, to) = (payments.Min(p => p.Row.Date).AddDays(-before), payments.Max(p => p.Row.Date).AddDays(after));
        var rows = await db.Transactions.Where(t => cards.Contains(t.AccountId) && t.Date >= from && t.Date <= to && t.SettledBy == null && t.TransferId == null && t.TransferAccountId == null)
            .OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        var fitsOf = await FitsOfAsync(sharing, rows, ct);
        var refunds = await RefundDoubt.MayBeRefundsAsync(db, rows, await LearntTransfers.WordsAsync(db, ct), ct);
        var byCard = rows.ToLookup(r => r.AccountId);
        return payment =>
        {
            var on = payment.Row.Date;
            // An earlier one in this very search may have settled some.
            var near = byCard[payment.Row.AccountId].Where(r => r.SettledBy is null && r.Date >= on.AddDays(-before) && r.Date <= on.AddDays(after)).ToLookup(r => r.Date >= StartFor(sharing, payment));
            return new([.. near[true].Select(r => fitsOf(r, payment.Payer) with { Unsure = r.AmountCents > 0 && !refunds.Contains(r.Id) }).Where(c => c.Fit.Cents != 0)], near[false].Any());
        };
    }

    /// <summary>The first day a purchase can be for the budget that paid.</summary>
    public static DateOnly StartFor(Sharing sharing, CardPaymentRow payment) => sharing.Starts.TryGetValue(payment.Payer, out var start) && start > sharing.From ? start : sharing.From!.Value;

    /// <summary>The purchases that payments settled.</summary>
    public async Task<ILookup<Guid, SettleCandidate>> SettledAsync(Sharing sharing, IReadOnlyCollection<CardPaymentRow> payments, CancellationToken ct)
    {
        var ids = payments.Select(p => p.Row.Id).ToArray();
        var rows = await db.Transactions.AsNoTracking().Where(t => t.SettledBy != null && ids.Contains(t.SettledBy.Value)).OrderBy(t => t.Date).ThenBy(t => t.Id).ToListAsync(ct);
        var (fitsOf, payers) = (await FitsOfAsync(sharing, rows, ct), payments.ToDictionary(p => p.Row.Id, p => p.Payer));
        return rows.ToLookup(r => r.SettledBy!.Value, r => fitsOf(r, payers[r.SettledBy!.Value]));
    }

    /// <summary>Whether a budget's payment can have been for a purchase or a part of one: nobody said it was for another, and it isn't income.</summary>
    /// <param name="payer">The budget; null when it isn't known, which can only be for what nobody said anything of.</param>
    internal static bool CanPayFor(Guid? payer, Guid? said, bool isIncome) => !isIncome && (said is null || said == payer);

    /// <summary>How much of each of these a budget can have paid for.</summary>
    private async Task<Func<TransactionEntity, Guid, SettleCandidate>> FitsOfAsync(Sharing sharing, List<TransactionEntity> rows, CancellationToken ct)
    {
        var income = (await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var ids = rows.Where(r => r.IsSplit).Select(r => r.Id).ToArray();
        var parts = (ids.Length == 0 ? [] : await db.TransactionSplits.AsNoTracking().Where(s => ids.Contains(s.TransactionId)).ToListAsync(ct)).ToLookup(s => s.TransactionId);
        return (row, payer) =>
        {
            var said = row.ForChosenBy == ForSource.Person ? row.ForBudgetId : null;
            var whole = row.IsSplit ? [.. parts[row.Id].Select(p => (p.AmountCents, Category: (Guid?)p.CategoryId, Said: p.ForBudgetId ?? said))] : new[] { (row.AmountCents, Category: row.CategoryId, Said: said) };
            var could = whole.Where(p => CanPayFor(payer, p.Said, p.Category is { } id && income.Contains(id))).ToList();
            // Whom it would be for without a payment's word.
            var theirs = could.Count > 0 && could.TrueForAll(p => sharing.Resolve(row.AccountId, p.Category, p.Said ?? row.ForBudgetId, row.Date).Budget == payer);
            return new SettleCandidate(row, new(row.Id, row.Date, -could.Sum(p => p.AmountCents), theirs));
        };
    }

    /// <summary>Says which purchases a payment was for: none when it wasn't for particular ones.</summary>
    public void Settle(CardPaymentRow payment, IReadOnlyList<TransactionEntity> purchases, Settling how)
    {
        foreach (var row in purchases) (row.SettledBy, row.SettledFor) = (payment.Row.Id, payment.Payer);
        payment.Row.Settling = how;
        Record(changes, payment.Row, how == Settling.Left ? "settled_none" : "settled", purchases.Count, how == Settling.Prospera ? TransferRules.ByItself(home).Wide.SettleDays : null);
    }

    /// <summary>Takes back what a payment was for.</summary>
    /// <param name="undone">A person did, so Prospera doesn't choose for it again.</param>
    public static async Task ReleaseAsync(ProsperaDbContext db, ChangeRecorder changes, TransactionEntity payment, bool undone, CancellationToken ct)
    {
        var purchases = await db.Transactions.Where(t => t.SettledBy == payment.Id).ToListAsync(ct);
        foreach (var row in purchases) (row.SettledBy, row.SettledFor) = (null, null);
        if (purchases.Count > 0 || (undone && payment.Settling == Settling.Left)) Record(changes, payment, "settling_undone", purchases.Count, null);
        payment.Settling = undone ? Settling.Undone : Settling.None;
    }

    /// <summary>
    /// Takes back what no longer holds because these transactions changed: what they settled when they are payments, and everything their payment settled when they
    /// are purchases of it. For those that are deleted, unlinked, or are transfers after all.
    /// </summary>
    /// <param name="waited">Payments whose other side was found on the account they were said to come from: what was said of them still holds.</param>
    public static async Task DissolveAsync(ProsperaDbContext db, ChangeRecorder changes, IReadOnlyCollection<TransactionEntity> rows, CancellationToken ct, IReadOnlyCollection<Guid>? waited = null)
    {
        var ids = rows.Where(r => r.Settling != Settling.None && waited?.Contains(r.Id) != true).Select(r => r.Id).Concat(rows.Select(r => r.SettledBy).OfType<Guid>()).Distinct().ToArray();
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

    /// <param name="within">In how many days Prospera looked for them; null when a person said so.</param>
    private static void Record(ChangeRecorder changes, TransactionEntity payment, string action, int count, int? within)
    {
        var number = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        FieldChange[] about = [new("amount_cents", null, RecordedField.Cents("", payment.AmountCents).Value), new("count", null, number)];
        changes.Record(RecordTypes.Transaction, payment.Id, action, within is { } days
            ? [.. about, new("by", null, PaymentLinker.Name), new("reason", null, count == 1 ? $"the only purchase in {days} days of that amount" : $"the only {number} purchases in {days} days that come to it")] : about);
    }
}
