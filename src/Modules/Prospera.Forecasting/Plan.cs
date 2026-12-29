namespace Prospera.Forecasting;

/// <summary>
/// Everything a forecast is worked out from. Balances are as at the start of the first day; both ends are included.
/// An amount that is indexed steps on the household's day for it (<see cref="Assumptions"/>) each year after the date it is as at (<c>AmountAsAt</c>), which is the start unless it
/// says otherwise. That is the date someone stated the amount for, not the date it is first due.
/// </summary>
/// <param name="Records">
/// The plan before a scenario changed it; null when nothing has. What came before the start goes by it: the first tax year's
/// estimate, and the interest waiting to be charged.
/// </param>
/// <param name="WithoutTax">
/// Whether nothing is worked out from pay before tax or taxable income: no tax is settled, and no pay puts anything into super. Whoever
/// builds the plan leaves pays out of it, and gives what arrives as income. A scenario keeps this as it is.
/// </param>
public sealed record Plan(DateOnly Start, DateOnly End, IReadOnlyList<PlanPerson> People, IReadOnlyList<PlanAccount> Accounts,
    IReadOnlyList<Pay> Pays, IReadOnlyList<Flow> Flows, IReadOnlyList<SpendingLine> Spending, IReadOnlyList<Rental> Rentals,
    Assumptions Assumptions, RunBack? RunBack = null, Plan? Records = null, bool WithoutTax = false);

/// <summary>
/// What was paid from 1 July to the start, before the first date of its schedule. It counts for the first tax year's estimate
/// only, and stays as it is whatever a scenario changes.
/// </summary>
public sealed record RunBack(IReadOnlyList<PaidBefore<Pay>> Pays, IReadOnlyList<PaidBefore<Flow>> Flows, IReadOnlyList<EarnedBefore>? Earned = null);

/// <summary>Interest or dividends that came between 1 July and the start, by the account that earned them.</summary>
public sealed record EarnedBefore(Guid Account, bool Dividends, long Cents);

/// <param name="Assumed">Whether nothing shows that it was paid that often: it is taken to have run since 1 July.</param>
public sealed record PaidBefore<T>(T What, int Times, bool Assumed);

public sealed record PlanPerson(Guid Id, string Name, int CreatedOrder, long OtherDeductionsYearlyCents = 0);

public enum AccountType { Cash, Offset, Savings, Card, Loan, Super, Shares, Property, Vehicle, OtherAsset, OtherDebt }

internal static class AccountTypes
{
    /// <summary>Whether it is money at hand: an everyday, offset or savings account.</summary>
    public static bool HoldsCash(this AccountType type) => type is AccountType.Cash or AccountType.Offset or AccountType.Savings;
}

/// <summary>An account. Its balance is negative while money is owed. Without terms it only holds a balance.</summary>
/// <param name="ChangeId">The scenario change that added it; its interest, growth and repayments carry it.</param>
/// <param name="Known">For an account with interest or repayments, what its opening balance has in it. Without it, everything up to the start and a charge on that day.</param>
public sealed record PlanAccount(Guid Id, string Name, AccountType Type, long OpeningCents, IReadOnlyList<Owner> Owners,
    AccountTerms? Terms = null, Guid? ChangeId = null, Known? Known = null);

/// <summary>How far an account's records go.</summary>
/// <param name="Through">The last day the opening balance has in it.</param>
/// <param name="Has">What moved before the start and is in the balance, back to the last interest that it has. With <paramref name="Lacks"/> it tells what the balance was each night.</param>
/// <param name="Lacks">What moved before the start and isn't in the balance: each is a flow on the first day.</param>
/// <param name="ShortPercent">How much less than is due still pays it, as for any other payment.</param>
/// <param name="Early">The next due date from the start on, and what was repaid before the start that can only be for it.</param>
public sealed record Known(DateOnly Through, IReadOnlyList<Moved> Has, IReadOnlyList<Moved> Lacks, int ShortPercent, IReadOnlyList<Moved>? Early = null)
{
    /// <summary>How much more the balance really was at the close of a day than the opening one says. Interest it lacks isn't in this.</summary>
    internal long Since(DateOnly day) => Lacks.Where(m => m.On <= day).Sum(m => m.Cents) - Has.Where(m => m.On > day).Sum(m => m.Cents);

    /// <summary>Whether what is due on a day was paid before the start, at once or in parts: all but <see cref="ShortPercent"/> of it. Twice as much is something else.</summary>
    internal bool Settles(DateOnly due, long cents)
    {
        var early = Early?.Where(e => e.On == due).Select(e => e.Cents).ToList() ?? [];
        return early.Append(early.Sum()).Any(e => e >= cents - Rates.Portion(cents, ShortPercent, 100) && e < 2 * cents) && early.Count > 0;
    }
}

/// <param name="On">The day it moved, or for a repayment that is early, the day it is due.</param>
/// <param name="Cents">Positive when it added to the balance.</param>
public sealed record Moved(DateOnly On, long Cents);

public abstract record AccountTerms
{
    /// <summary>The accounts these terms move money to or from, which the plan must have.</summary>
    internal virtual IEnumerable<Guid> MovesMoneyWith => [];
}

public enum FlowKind { Income, Bill, Transfer }

public enum Indexation { None, Inflation, Wages, Own }

public enum FlowTax { None, Assessable, RentalIncome, RentalCost }

/// <summary>Dated money. The amount is positive; the kind gives the direction. A transfer goes from the account to the other one.</summary>
/// <param name="Debt">An account that this pays off, or that a transfer brings money for: it stops when nothing is owed there. Income and bills have it only for one without terms.</param>
/// <param name="CaughtUp">Whether it was due or moved before the start, and is on the first day because the opening balances lack it. No scenario changes it.</param>
public sealed record Flow(Guid Id, string Name, FlowKind Kind, Guid Account, Guid? ToAccount, long AmountCents, Schedule Schedule,
    Indexation Index = Indexation.None, int OwnRateBp = 0, FlowTax Tax = FlowTax.None, Guid? RentalId = null, Guid? ChangeId = null,
    DateOnly? AmountAsAt = null, Guid? Debt = null, bool CaughtUp = false);

/// <summary>Week-to-week costs, taken in day parts. Both dates are included.</summary>
/// <param name="Kept">What else the whole weekly amount pays for, so that a scenario can set it; null when this is all of it.</param>
/// <param name="Set">What a scenario set the whole weekly amount to, in place of <paramref name="WeeklyCents"/>.</param>
/// <param name="Months">What a day of each month has of the amount, January first, in ten-thousandths. Changes are to the amount and leave the months as they are. Null is all the same.</param>
/// <param name="ToAccount">Where the money goes when it isn't spent: an account that an envelope puts it into.</param>
public sealed record SpendingLine(Guid Id, string Name, Guid Account, long WeeklyCents, Indexation Index = Indexation.Inflation,
    DateOnly? From = null, DateOnly? To = null, Guid? ChangeId = null, DateOnly? AmountAsAt = null, Repays? Repays = null,
    Guid? ToAccount = null, Kept? Kept = null, SetAmount? Set = null, IReadOnlyList<int>? Months = null);

/// <summary>
/// The loans and cards whose repayments come out of a weekly amount too. What is spent is only what they leave of it when it is
/// decided, and only that rises with prices. A repayment that rises takes from it, never to less than nothing. One that falls
/// or ends frees its money: it stays in the account.
/// </summary>
/// <param name="ShareBp">How much of the repayments, for a line that a scenario has cut or raised by a percentage.</param>
/// <param name="Only">Whether the amount is for nothing else, so that nothing is spent once they have ended.</param>
public sealed record Repays(IReadOnlyList<Guid> Accounts, int ShareBp = 10_000, bool Only = false);

/// <summary>
/// The whole weekly amount of an envelope from a date on, as a scenario sets it. What its bills and repayments come to each day,
/// after every change to them, comes off it, and the rest is spent. What one that ends by itself took is freed, as ever.
/// </summary>
/// <param name="ShareBp">The line's part of what they leave.</param>
public sealed record SetAmount(long WeeklyCents, DateOnly From, int ShareBp = 10_000);

/// <summary>The rest of an envelope that a spending line is a part of.</summary>
/// <param name="BillsWeekly">What its bills and transfers come to a week. They are in the plan by themselves.</param>
/// <param name="ShareBp">The line's part of what they leave.</param>
/// <param name="Bills">Which flows they are, those that the plan has.</param>
public sealed record Kept(long BillsWeekly, int ShareBp = 10_000, IReadOnlyList<KeptBill>? Bills = null);

/// <param name="Weekly">Its part of what they come to.</param>
public sealed record KeptBill(Guid Flow, long Weekly);

/// <summary>A salary. Without a pay after tax, that is estimated from the year's tax.</summary>
public sealed record Pay(Guid Id, Guid PersonId, string Name, Guid Account, long GrossYearlyCents, Schedule Schedule,
    long? NetPerPayCents, long SacrificePerPayCents = 0, Guid? SuperAccount = null, int PercentOfPayBp = 10_000, Guid? ChangeId = null,
    DateOnly? AmountAsAt = null);

/// <summary>An investment property. The flows that name it are its rent and costs.</summary>
/// <param name="InterestYearlyCents">
/// What its loan costs a year when the loan has no terms to charge it by, until a day when that is given. It is only for tax:
/// the repayments move the money.
/// </param>
/// <param name="From">When it was bought, if that is after the start: capital works count from then.</param>
public sealed record Rental(Guid Id, Guid PropertyAccount, Guid? LoanAccount, long CapitalWorksYearlyCents,
    bool LossesReduceOtherIncome = true, DateOnly? From = null, long InterestYearlyCents = 0, DateOnly? InterestUntil = null);

/// <summary>A movement in rates from a date on. Several add up.</summary>
public sealed record RateShift(DateOnly From, RateScope Scope, int DeltaBp, Guid? ChangeId = null);

/// <summary>A day of every year, that every year has.</summary>
public readonly record struct YearDay(int Month, int Day)
{
    public DateOnly In(int year) => new(year, Month, Day);

    public bool Is(DateOnly date) => date.Month == Month && date.Day == Day;
}

public enum RateScope { VariableLoans, Savings, Both }

/// <param name="Rises">The day each year when what is indexed steps. It has nothing to do with the tax year.</param>
public sealed record Assumptions(YearDay Rises, int InflationBp = 250, int WageGrowthBp = 300, IReadOnlyList<RateShift>? RateShifts = null,
    int SettlementMonth = 10, int SettlementDay = 31);
