using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Recurring;

/// <summary>One date an item is due on, with what a transaction must be like to pay it.</summary>
/// <param name="OtherAccountId">The other end of a transfer; null for the other kinds.</param>
/// <param name="ToLoan">Whether it is a repayment into a loan, which may be made earlier than anything else.</param>
public sealed record ItemDue(Guid ItemId, DateOnly Due, long PlannedCents, bool Varies, Guid AccountId, string MatchText, Guid? OtherAccountId = null, bool ToLoan = false);

/// <summary>A transaction that may pay something.</summary>
/// <param name="TransferAccountId">The account at the other end when someone confirmed that it is a transfer.</param>
/// <param name="PairId">The transfer's other transaction, when it has one.</param>
/// <param name="Sorted">Whether it has a category, so it isn't an unconfirmed transfer.</param>
public sealed record Candidate(
    Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string MatchText, Guid? TransferAccountId = null, Guid? PairId = null, bool Sorted = false);

/// <summary>What someone said about one occurrence.</summary>
public sealed record OccurrenceException(Guid ItemId, DateOnly Due, ExceptionKind Kind, Guid? TransactionId);

/// <summary>
/// One date an item is due on, and what became of it. A transfer is paid once either account has shown it. The transaction, amount
/// and date are the item's own account's when that is one of them, otherwise the other's. Amounts are from the item's account's side.
/// </summary>
/// <param name="Other">What the account at the other end has shown, as it is there; null when it hasn't.</param>
public sealed record DueOccurrence(
    Guid ItemId, DateOnly Due, long PlannedCents, OccurrenceState State, Guid? TransactionId = null, long? ActualCents = null, DateOnly? PaidOn = null, bool Corrected = false,
    Candidate? Other = null)
{
    /// <summary>
    /// What it will be once the household reaches the date of a transaction that is entered already, by someone whose day began earlier. Null
    /// when there is none. Until then nothing counts it.
    /// </summary>
    public DueOccurrence? Ahead { get; init; }

    /// <summary>Whether the item's own account has shown it.</summary>
    public bool InAccount => TransactionId is not null && TransactionId != Other?.Id;

    /// <summary>When the item's own account showed it, and when the one at the other end did; null where it hasn't.</summary>
    public DateOnly? InAccountOn => InAccount ? PaidOn : null;
    public DateOnly? InOtherOn => Other?.Date;

    /// <summary>Whether it is still expected to happen: due, or late.</summary>
    public bool IsOwing => State is OccurrenceState.Due or OccurrenceState.Late;
}

/// <summary>Finds which transaction paid which occurrence.</summary>
public static class OccurrenceMatcher
{
    /// <summary>
    /// What became of each due date, in the order given. The nearest pairs are matched first, and a transaction pays one
    /// occurrence at most. A tie goes to the earlier transaction, then the earlier due date. Each account of a transfer has a
    /// transaction of its own for it: once one is known, the other is what it is linked to, or what mirrors it. A transaction dated
    /// after today pays nothing yet, as no balance has it either: <see cref="DueOccurrence.Ahead"/> says what it will.
    /// </summary>
    public static IReadOnlyList<DueOccurrence> Match(
        IReadOnlyList<ItemDue> dues, IReadOnlyList<Candidate> transactions, IReadOnlyList<OccurrenceException> exceptions, DateOnly today, PaymentMatch match)
    {
        var here = transactions.Where(t => t.Date <= today).ToList();
        var now = MatchAll(dues, here, exceptions, today, match);
        if (here.Count == transactions.Count) return now;
        return [.. now.Zip(MatchAll(dues, transactions, exceptions, today, match), (one, then) =>
            (one.TransactionId, one.Other?.Id) == (then.TransactionId, then.Other?.Id) || then.State != OccurrenceState.Paid ? one : one with { Ahead = then })];
    }

    /// <summary>The same with every transaction, whether or not the household has reached its date.</summary>
    private static IReadOnlyList<DueOccurrence> MatchAll(
        IReadOnlyList<ItemDue> dues, IReadOnlyList<Candidate> transactions, IReadOnlyList<OccurrenceException> exceptions, DateOnly today, PaymentMatch match)
    {
        var corrections = exceptions.ToDictionary(e => (e.ItemId, e.Due));
        var taken = exceptions.Where(e => e.Kind == ExceptionKind.PaidBy).Select(e => e.TransactionId!.Value).ToHashSet();
        var byId = transactions.ToDictionary(t => t.Id);
        var byDay = transactions.ToLookup(t => (t.AccountId, t.Date));
        var (own, other) = (new Dictionary<(Guid, DateOnly), Candidate>(), new Dictionary<(Guid, DateOnly), Candidate>());

        foreach (var due in dues)
        {
            if (corrections.GetValueOrDefault(KeyOf(due)) is { Kind: ExceptionKind.PaidBy } chosen && byId.TryGetValue(chosen.TransactionId!.Value, out var transaction)) Settle(due, transaction);
        }

        var open = dues.Where(d => !corrections.ContainsKey(KeyOf(d))).ToList();
        SettleNearest(open.SelectMany(d => Near(d.Due, d.AccountId, match.Before(d), match.DaysAfter).Where(t => Recognises(d, t, match)).Select(t => (Due: d, Transaction: t)))
            .Concat(open.SelectMany(d => Near(d.Due, d.OtherAccountId, match.Before(d), match.DaysAfter).Where(t => RecognisesOther(d, t, match)).Select(t => (Due: d, Transaction: t)))));
        // The other half of one that is known.
        SettleNearest(dues.Where(d => d.OtherAccountId is not null).SelectMany(d =>
        {
            var (here, there) = (own.GetValueOrDefault(KeyOf(d)), other.GetValueOrDefault(KeyOf(d)));
            if (here is null == there is null) return [];
            var known = here ?? there!;
            return Near(known.Date, here is null ? d.AccountId : d.OtherAccountId, match.DaysApart, match.DaysApart)
                .Where(t => IsUnconfirmed(t) && t.AmountCents == -known.AmountCents).Select(t => (Due: d, Transaction: t));
        }));
        // Banks word a transfer differently at each end, so what arrives may be known by its exact amount alone.
        SettleNearest(open.Where(d => !own.ContainsKey(KeyOf(d)) && !other.ContainsKey(KeyOf(d))).SelectMany(d =>
            Near(d.Due, d.OtherAccountId, match.Before(d), match.DaysAfter).Where(t => IsUnconfirmed(t) && t.AmountCents == -d.PlannedCents).Select(t => (Due: d, Transaction: t))));

        return [.. dues.Select(due =>
        {
            var key = KeyOf(due);
            var correction = corrections.GetValueOrDefault(key);
            if (correction?.Kind == ExceptionKind.Skipped) return new DueOccurrence(due.ItemId, due.Due, due.PlannedCents, OccurrenceState.Skipped, Corrected: true);
            var (here, there) = (own.GetValueOrDefault(key), other.GetValueOrDefault(key));
            return (here ?? there) is not { } paid
                ? new DueOccurrence(due.ItemId, due.Due, due.PlannedCents, Unpaid(due.Due, today, match), Corrected: correction is not null)
                : new DueOccurrence(due.ItemId, due.Due, due.PlannedCents, OccurrenceState.Paid, paid.Id, here?.AmountCents ?? -paid.AmountCents, paid.Date, correction is not null, there);
        })];

        IEnumerable<Candidate> Near(DateOnly day, Guid? account, int before, int after) => account is not { } id ? []
            : Enumerable.Range(-before, before + after + 1).Select(offset => day.DayNumber + offset).Where(d => d >= 0 && d <= DateOnly.MaxValue.DayNumber)
                .SelectMany(d => byDay[(id, DateOnly.FromDayNumber(d))]);

        void SettleNearest(IEnumerable<(ItemDue Due, Candidate Transaction)> pairs)
        {
            foreach (var (due, transaction) in pairs.OrderBy(p => Math.Abs(p.Transaction.Date.DayNumber - p.Due.Due.DayNumber))
                .ThenBy(p => p.Transaction.Date).ThenBy(p => p.Due.Due).ThenBy(p => p.Due.ItemId).ThenBy(p => p.Transaction.Id).ToList())
            {
                if (!taken.Contains(transaction.Id) && !SideOf(due, transaction).ContainsKey(KeyOf(due))) Settle(due, transaction);
            }
        }

        // With a confirmed transfer comes its other transaction.
        void Settle(ItemDue due, Candidate transaction)
        {
            SideOf(due, transaction)[KeyOf(due)] = transaction;
            taken.Add(transaction.Id);
            if (due.OtherAccountId is null || transaction.PairId is not { } id || !byId.TryGetValue(id, out var pair)) return;
            if (pair.AccountId == (transaction.AccountId == due.AccountId ? due.OtherAccountId : due.AccountId) && taken.Add(id)) SideOf(due, pair)[KeyOf(due)] = pair;
        }

        Dictionary<(Guid, DateOnly), Candidate> SideOf(ItemDue due, Candidate transaction) => transaction.AccountId == due.OtherAccountId ? other : own;
    }

    /// <summary>Whether a transaction in the item's own account is like the ones that pay this, whatever its date. A confirmed transfer to another account than the item's isn't.</summary>
    public static bool Recognises(ItemDue due, Candidate transaction, PaymentMatch match) =>
        transaction.AccountId == due.AccountId
        && (due.OtherAccountId is null || transaction.TransferAccountId is null || transaction.TransferAccountId == due.OtherAccountId)
        && Math.Sign(transaction.AmountCents) == Math.Sign(due.PlannedCents)
        && transaction.MatchText.Contains(due.MatchText, StringComparison.Ordinal)
        && IsClose(due, transaction.AmountCents, match);

    /// <summary>The same in the account at the other end, where a confirmed transfer needs no text.</summary>
    private static bool RecognisesOther(ItemDue due, Candidate transaction, PaymentMatch match) =>
        transaction.AccountId == due.OtherAccountId
        && Math.Sign(transaction.AmountCents) == -Math.Sign(due.PlannedCents)
        && (transaction.TransferAccountId is { } from ? from == due.AccountId : transaction.MatchText.Contains(due.MatchText, StringComparison.Ordinal))
        && IsClose(due, -transaction.AmountCents, match);

    private static bool IsClose(ItemDue due, long cents, PaymentMatch match) => due.Varies || Math.Abs(cents - due.PlannedCents) * 100 <= Math.Abs(due.PlannedCents) * match.AmountPercent;

    private static bool IsUnconfirmed(Candidate transaction) => transaction is { TransferAccountId: null, Sorted: false };

    private static (Guid, DateOnly) KeyOf(ItemDue due) => (due.ItemId, due.Due);

    /// <summary>What a date is while nothing has paid it.</summary>
    public static OccurrenceState Unpaid(DateOnly due, DateOnly today, PaymentMatch match) =>
        due >= today ? OccurrenceState.Due : today.DayNumber - due.DayNumber <= match.LateDays ? OccurrenceState.Late : OccurrenceState.Missed;
}
