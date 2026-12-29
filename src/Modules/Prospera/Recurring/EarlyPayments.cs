using Prospera.Forecasting;
using Prospera.Server.Data;

namespace Prospera.Server.Recurring;

/// <summary>A date nothing has paid yet.</summary>
/// <param name="Since">The earliest day a payment can have been for it (<see cref="EarlyPayments.Since"/>).</param>
/// <param name="Last">When the item was last paid, if that is known.</param>
public sealed record OwingDue(ItemDue Due, DateOnly Since, LastPayment? Last);

/// <summary>
/// Which payment may have been for a bill though it came too early, or was too different, to be marked as that. It only keeps a person from being told that a bill is due, and has them asked
/// instead: nothing is linked by it, and no figure goes by it.
/// </summary>
public static class EarlyPayments
{
    /// <summary>
    /// The earliest day a payment can have been for a date: as long before as anyone can be told of it. Not while it can still be for the date before, which is until the middle of the two when
    /// nothing is known to have settled that one.
    /// </summary>
    public static DateOnly Since(Frequency frequency, DateOnly due, bool previousSettled, PaymentMatch match)
    {
        var longest = due.AddDays(-RecurringItemEntity.RemindDaysMax);
        var before = new Schedule(frequency, due).BackTo(due.AddMonths(-13)).First();
        var free = before.AddDays((previousSettled ? match.DaysAfter : (due.DayNumber - before.DayNumber) / 2) + 1);
        return free > longest ? free : longest;
    }

    /// <summary>For each of the dates one payment at most, and each payment for one date: the nearest amounts first, then the nearest days.</summary>
    /// <param name="payments">What went out and pays no other date.</param>
    public static IReadOnlyDictionary<(Guid ItemId, DateOnly Due), LastPayment> Find(IReadOnlyList<OwingDue> owing, IReadOnlyList<Candidate> payments)
    {
        var (found, taken) = (new Dictionary<(Guid, DateOnly), LastPayment>(), new HashSet<Guid>());
        foreach (var (due, payment) in owing.SelectMany(o => payments.Where(p => MayBe(o, p)).Select(p => (o.Due, Payment: p)))
            .OrderBy(m => Math.Abs(m.Payment.AmountCents - m.Due.PlannedCents)).ThenBy(m => Math.Abs(m.Payment.Date.DayNumber - m.Due.Due.DayNumber))
            .ThenBy(m => m.Due.Due).ThenBy(m => m.Due.ItemId).ThenBy(m => m.Payment.Id))
        {
            if (!found.ContainsKey((due.ItemId, due.Due)) && taken.Add(payment.Id)) found[(due.ItemId, due.Due)] = new(payment.Id, payment.Date, payment.AmountCents);
        }

        return found;
    }

    private static bool MayBe(OwingDue owing, Candidate payment) =>
        payment.AccountId == owing.Due.AccountId && payment.Date >= owing.Since && Math.Sign(payment.AmountCents) == Math.Sign(owing.Due.PlannedCents)
        && payment.MatchText.Contains(owing.Due.MatchText, StringComparison.Ordinal)
        && (PaymentMatch.IsAbout(payment.AmountCents, owing.Due.PlannedCents) || owing is { Due.Varies: true, Last: { } last } && PaymentMatch.IsAbout(payment.AmountCents, last.Cents));
}
