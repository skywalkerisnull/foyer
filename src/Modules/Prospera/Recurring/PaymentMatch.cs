using Prospera.Server.Infrastructure;

namespace Prospera.Server.Recurring;

/// <summary>How near a payment must be to what is due to pay it, as the home chose.</summary>
/// <param name="DaysBefore">How early it may be.</param>
/// <param name="LoanDaysBefore">How early a loan repayment may be.</param>
/// <param name="LateDays">How long what nothing paid is late, and still expected. Never less than <paramref name="DaysAfter"/>: their bounds see to it.</param>
/// <param name="AmountPercent">How far its amount may be from the planned one.</param>
/// <param name="DaysApart">How far apart the two accounts of a transfer may date it: <see cref="Transactions.TransferRules.DaysApart"/>.</param>
public sealed record PaymentMatch(int DaysBefore, int LoanDaysBefore, int DaysAfter, int LateDays, int AmountPercent, int DaysApart)
{
    public static PaymentMatch Of(HomeChoices home) => new(home.Get(ProsperaSettings.MatchBefore), home.Get(ProsperaSettings.MatchLoanBefore), home.Get(ProsperaSettings.MatchAfter),
        home.Get(ProsperaSettings.LateFor), home.Get(ProsperaSettings.MatchAmount), home.Get(ProsperaSettings.TransferApart));

    /// <summary>The rules of a home that chose nothing. What Prospera marks or links by itself because it pays something goes by these, whatever the home chose.</summary>
    public static PaymentMatch Usually { get; } = new(ProsperaSettings.MatchBefore.Usually(), ProsperaSettings.MatchLoanBefore.Usually(), ProsperaSettings.MatchAfter.Usually(),
        ProsperaSettings.LateFor.Usually(), ProsperaSettings.MatchAmount.Usually(), ProsperaSettings.TransferApart.Usually());

    /// <summary>
    /// Whether a payment is about what was planned: no further from it than half. Between the two is a changed price; beyond it is likely another bill with the same words, such as an insurer's
    /// monthly one beside its yearly one.
    /// </summary>
    public static bool IsAbout(long cents, long planned) => Math.Abs(cents - planned) * 2 <= Math.Abs(planned);

    /// <summary>The earliest that anything may be paid.</summary>
    public int EarliestDays => Math.Max(DaysBefore, LoanDaysBefore);

    /// <summary>
    /// How far outside a period dues must be given for those inside it to come out the same whatever the period. A pair gives way only to a nearer one, which gives way only to a nearer one
    /// still, so together they reach no further than the square of the furthest there is, and the same again for the other half of a transfer.
    /// </summary>
    public int Margin => Math.Max(90, Reach * (Reach + 1) + DaysApart * DaysApart);

    private int Reach => Math.Max(EarliestDays, DaysAfter);

    /// <summary>How early what is due may be paid.</summary>
    public int Before(ItemDue due) => due.ToLoan ? LoanDaysBefore : DaysBefore;
}
