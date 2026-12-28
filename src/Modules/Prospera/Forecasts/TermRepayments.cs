using Prospera.Contracts.V1;
using Prospera.Server.Data;
using LoanTerms = Prospera.Forecasting.LoanTerms;

namespace Prospera.Server.Forecasts;

/// <summary>Which recurring transfer into a loan is the repayment that its terms make already. Any other is paid besides it.</summary>
internal static class TermRepayments
{
    /// <summary>
    /// Of the transfers from the account that the terms name, the one as often as the repayment, and of those the nearest to the
    /// set repayment in a year, or the largest when none is set. When none comes from that account, the best of the others is taken to
    /// be it: a loan has one repayment of its own, and paying it from both would clear the loan too soon.
    /// </summary>
    /// <returns>Null when nothing recurring that goes on pays the loan. <c>Named</c> is whether it comes from the account the terms name.</returns>
    public static (RecurringItemEntity Item, bool Named)? Of(Guid loan, LoanTerms terms, IEnumerable<RecurringItemEntity> items, DateOnly start)
    {
        var (often, set) = (terms.Repayments.PerYear, terms.SetRepaymentCents * terms.Repayments.PerYear);
        var best = items.Where(i => To(i, start) == loan && GoesOn(i, start)).OrderBy(i => From(i, start) == terms.PaidFrom ? 0 : 1).ThenBy(i => i.Schedule.PerYear == often ? 0 : 1)
            .ThenBy(i => set > 0 ? Math.Abs(Yearly(i) - set) : -Yearly(i)).ThenBy(i => i.Id).FirstOrDefault();
        return best is null ? null : (best, From(best, start) == terms.PaidFrom);

        long Yearly(RecurringItemEntity item) => Math.Abs(item.AmountNext(start).AmountCents) * item.Schedule.PerYear;
    }

    /// <summary>The account a recurring transfer pays into; null for anything else.</summary>
    public static Guid? To(RecurringItemEntity item, DateOnly start) =>
        item.Kind != RecurringKind.Transfer ? null : item.AmountNext(start).AmountCents < 0 ? item.OtherAccountId : item.AccountId;

    public static bool GoesOn(RecurringItemEntity item, DateOnly start) => item.Schedule.NextAfter(start.AddDays(-1)) is not null;

    private static Guid? From(RecurringItemEntity item, DateOnly start) => item.AmountNext(start).AmountCents < 0 ? item.AccountId : item.OtherAccountId;
}
