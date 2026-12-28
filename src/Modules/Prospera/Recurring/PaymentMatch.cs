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

    /// <summary>What Prospera marks or links by itself because it pays something goes by.</summary>
    public static Transactions.ByItself<PaymentMatch> ByItself(HomeChoices home)
    {
        var chosen = Of(home);
        var usual = new PaymentMatch(ProsperaSettings.MatchBefore.Usually(), ProsperaSettings.MatchLoanBefore.Usually(), ProsperaSettings.MatchAfter.Usually(), chosen.LateDays,
            ProsperaSettings.MatchAmount.Usually(), ProsperaSettings.TransferApart.Usually());
        return new(Between(Math.Min), usual, Between(Math.Max));

        PaymentMatch Between(Func<int, int, int> which) => new(which(chosen.DaysBefore, usual.DaysBefore), which(chosen.LoanDaysBefore, usual.LoanDaysBefore), which(chosen.DaysAfter, usual.DaysAfter),
            chosen.LateDays, which(chosen.AmountPercent, usual.AmountPercent), which(chosen.DaysApart, usual.DaysApart));
    }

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
