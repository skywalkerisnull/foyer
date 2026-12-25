using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Recurring;

/// <summary>One date an item is due on, with what a transaction must be like to pay it.</summary>
public sealed record ItemDue(Guid ItemId, DateOnly Due, long PlannedCents, bool Varies, Guid AccountId, string MatchText);

/// <summary>A transaction that may pay something.</summary>
public sealed record Candidate(Guid Id, Guid AccountId, DateOnly Date, long AmountCents, string MatchText);

/// <summary>What someone said about one occurrence.</summary>
public sealed record OccurrenceException(Guid ItemId, DateOnly Due, ExceptionKind Kind, Guid? TransactionId);

/// <summary>One date an item is due on, and what became of it. Amounts are from the item's account's side.</summary>
public sealed record DueOccurrence(
    Guid ItemId, DateOnly Due, long PlannedCents, OccurrenceState State, Guid? TransactionId = null, long? ActualCents = null, DateOnly? PaidOn = null, bool Corrected = false)
{
    /// <summary>Whether it is still expected to happen: due, or late.</summary>
    public bool IsOwing => State is OccurrenceState.Due or OccurrenceState.Late;
}

/// <summary>Finds which transaction paid which occurrence.</summary>
public static class OccurrenceMatcher
{
    public const int DaysBefore = 4;
    public const int DaysAfter = 6;
    public const int LateDays = 14;
    private const int AmountPercent = 5;

    /// <summary>
    /// How far outside a period dues must be given for those inside it to come out the same whatever the period. A pair gives
    /// way only to a nearer one, at most 12 days away, so what is further than this can't matter.
    /// </summary>
    public const int Margin = 90;

    /// <summary>
    /// What became of each due date, in the order given. The nearest pairs are matched first, and an occurrence and a
    /// transaction are each in one pair at most. A tie goes to the earlier transaction, then the earlier due date.
    /// </summary>
    public static IReadOnlyList<DueOccurrence> Match(
        IReadOnlyList<ItemDue> dues, IReadOnlyList<Candidate> transactions, IReadOnlyList<OccurrenceException> exceptions, DateOnly today)
    {
        var corrections = exceptions.ToDictionary(e => (e.ItemId, e.Due));
        var taken = exceptions.Where(e => e.Kind == ExceptionKind.PaidBy).Select(e => e.TransactionId!.Value).ToHashSet();
        var byId = transactions.ToDictionary(t => t.Id);
        var paid = new Dictionary<(Guid, DateOnly), Candidate>();

        var free = transactions.Where(t => !taken.Contains(t.Id)).ToLookup(t => (t.AccountId, t.Date));
        var pairs = from due in dues
                    where !corrections.ContainsKey((due.ItemId, due.Due))
                    from offset in Enumerable.Range(-DaysBefore, DaysBefore + DaysAfter + 1)
                    let day = due.Due.DayNumber + offset
                    where day >= 0 && day <= DateOnly.MaxValue.DayNumber
                    from transaction in free[(due.AccountId, DateOnly.FromDayNumber(day))]
                    where Recognises(due, transaction)
                    orderby Math.Abs(offset), transaction.Date, due.Due, due.ItemId, transaction.Id
                    select (Key: (due.ItemId, due.Due), Transaction: transaction);
        foreach (var (key, transaction) in pairs)
        {
            if (!paid.ContainsKey(key) && taken.Add(transaction.Id)) paid.Add(key, transaction);
        }

        return [.. dues.Select(due =>
        {
            var correction = corrections.GetValueOrDefault((due.ItemId, due.Due));
            if (correction?.Kind == ExceptionKind.Skipped) return new DueOccurrence(due.ItemId, due.Due, due.PlannedCents, OccurrenceState.Skipped, Corrected: true);
            var transaction = correction is null ? paid.GetValueOrDefault((due.ItemId, due.Due)) : byId.GetValueOrDefault(correction.TransactionId!.Value);
            return transaction is null
                ? new DueOccurrence(due.ItemId, due.Due, due.PlannedCents, Unpaid(due.Due, today), Corrected: correction is not null)
                : new DueOccurrence(due.ItemId, due.Due, due.PlannedCents, OccurrenceState.Paid, transaction.Id, transaction.AmountCents, transaction.Date, correction is not null);
        })];
    }

    /// <summary>Whether a transaction is like the ones that pay this, whatever its date.</summary>
    public static bool Recognises(ItemDue due, Candidate transaction) =>
        transaction.AccountId == due.AccountId
        && Math.Sign(transaction.AmountCents) == Math.Sign(due.PlannedCents)
        && transaction.MatchText.Contains(due.MatchText, StringComparison.Ordinal)
        && (due.Varies || Math.Abs(transaction.AmountCents - due.PlannedCents) * 100 <= Math.Abs(due.PlannedCents) * AmountPercent);

    private static OccurrenceState Unpaid(DateOnly due, DateOnly today) => (today.DayNumber - due.DayNumber) switch
    {
        <= 0 => OccurrenceState.Due,
        <= LateDays => OccurrenceState.Late,
        _ => OccurrenceState.Missed,
    };
}
