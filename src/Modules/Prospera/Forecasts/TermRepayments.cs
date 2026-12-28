using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using LoanTerms = Prospera.Forecasting.LoanTerms;
using RepaymentType = Prospera.Forecasting.RepaymentType;

namespace Prospera.Server.Forecasts;

/// <summary>A recurring transfer into a loan with terms: what it pays each time.</summary>
internal sealed record IntoLoan(Guid Item, Guid From, long Cents, int PerYear);

/// <param name="TowardCents">The part, each time, that the terms' own repayment stands for.</param>
/// <param name="BesidesCents">The part that is paid besides it.</param>
internal sealed record RepaymentParts(IntoLoan Transfer, long TowardCents, long BesidesCents);

/// <summary>How recurring transfers into a loan and the repayment that its terms make already come to one amount.</summary>
internal static class TermRepayments
{
    /// <summary>
    /// The transfers make up the terms' repayment first, those from the account that the terms name before the others, and the larger
    /// before the smaller. Only what they come to above it in a year is paid besides it, unless that is less than $1 a repayment, which is rounding.
    /// </summary>
    /// <param name="yearly">What the terms repay in a year.</param>
    /// <param name="perYear">In how many repayments.</param>
    public static IReadOnlyList<RepaymentParts> Of(IEnumerable<IntoLoan> transfers, Guid paidFrom, long yearly, int perYear)
    {
        var all = transfers.OrderBy(t => t.From == paidFrom ? 0 : 1).ThenByDescending(t => t.Cents * t.PerYear).ThenBy(t => t.Item).ToList();
        var above = all.Sum(t => t.Cents * t.PerYear) - yearly;
        if (above < 100 * perYear) return [.. all.Select(t => new RepaymentParts(t, t.Cents, 0))];
        var (parts, left) = (new List<RepaymentParts>(), yearly);
        foreach (var one in all)
        {
            var toward = Math.Min(one.Cents, left <= 0 ? 0 : (left - 1) / one.PerYear + 1);
            left -= toward * one.PerYear;
            parts.Add(new(one, toward, one.Cents - toward));
        }

        return parts;
    }

    /// <summary>What a loan's terms repay in a year, as they stand on the first day: the minimum or the set repayment, whichever is more.</summary>
    /// <param name="offset">What its offset accounts hold.</param>
    public static long Yearly(LoanTerms terms, long owed, long offset, DateOnly start)
    {
        if (owed <= 0) return 0;
        var (perYear, set) = (terms.Repayments.PerYear, terms.SetRepaymentCents * terms.Repayments.PerYear);
        var rate = (terms.Rates.Where(r => r.From <= start).MaxBy(r => r.From) ?? terms.Rates.MinBy(r => r.From))?.RateBp ?? 0;
        if (terms.Type == RepaymentType.InterestOnly && !(terms.InterestOnlyUntil < start)) return Math.Max(set, Rates.Portion(Math.Max(0, owed - offset), rate, 10_000));
        return Math.Max(set, Rates.Repayment(owed, rate, perYear, terms.Repayments.CountBetween(start, terms.TermEnds)) * perYear);
    }

    /// <summary>The account a recurring transfer pays into; null for anything else.</summary>
    public static Guid? To(RecurringItemEntity item, DateOnly start) =>
        item.Kind != RecurringKind.Transfer ? null : item.AmountNext(start).AmountCents < 0 ? item.OtherAccountId : item.AccountId;

    public static Guid From(RecurringItemEntity item, DateOnly start) => item.AmountNext(start).AmountCents < 0 ? item.AccountId : item.OtherAccountId!.Value;

    public static bool GoesOn(RecurringItemEntity item, DateOnly start) => item.Schedule.NextAfter(start.AddDays(-1)) is not null;

    /// <summary>The same item with only the part of each amount that is paid besides the terms. Null when there is none.</summary>
    public static RecurringItemEntity? Besides(RecurringItemEntity item, long toward) => item.Amounts.All(a => Math.Abs(a.AmountCents) <= toward) ? null : new()
    {
        Id = item.Id, Name = item.Name, Kind = item.Kind, AccountId = item.AccountId, Account = item.Account, OtherAccountId = item.OtherAccountId, OtherAccount = item.OtherAccount, PersonId = item.PersonId,
        Frequency = item.Frequency, FirstDue = item.FirstDue, LastDue = item.LastDue, MatchText = item.MatchText, TimeZone = item.TimeZone,
        // A cent keeps the way it goes when an amount is all for the terms.
        Amounts = [.. item.Amounts.Select(a => new RecurringAmountEntity { ItemId = a.ItemId, From = a.From, Varies = a.Varies, AmountCents = Math.Sign(a.AmountCents) * Math.Max(1, Math.Abs(a.AmountCents) - toward) })],
    };
}
