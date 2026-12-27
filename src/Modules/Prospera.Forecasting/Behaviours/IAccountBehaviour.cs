namespace Prospera.Forecasting.Behaviours;

/// <summary>
/// What an account does by itself, beyond holding a balance. One instance serves every run, so it keeps nothing: what an account
/// must remember from day to day is its <see cref="DayContext.State{T}"/>.
/// </summary>
internal interface IAccountBehaviour
{
    bool Handles(PlanAccount account);

    /// <summary>Step 1: rates.</summary>
    void StartOfDay(DayContext day, PlanAccount account) { }

    /// <summary>Step 2, after pays and income: what an account pays out, such as dividends.</summary>
    void MoneyIn(DayContext day, PlanAccount account) { }

    /// <summary>Step 4: how much of a payment the account takes, when it owes less than that.</summary>
    long Takes(DayContext day, PlanAccount account, long cents) => cents;

    /// <summary>Step 5: interest charged, then repayments.</summary>
    void LoanStep(DayContext day, PlanAccount account) { }

    /// <summary>Step 7: card payments.</summary>
    void CardStep(DayContext day, PlanAccount account) { }

    /// <summary>Step 6: what repaying the account comes to a week, as things are today.</summary>
    long RepaidWeekly(DayContext day, PlanAccount account) => 0;

    /// <summary>Step 9: interest accrues; at a month's end, savings interest and growth.</summary>
    void Close(DayContext day, PlanAccount account) { }
}

internal static class Behaviours
{
    /// <summary>At most one handles an account: the first that does.</summary>
    public static readonly IReadOnlyList<IAccountBehaviour> All =
    [
        new LoanBehaviour(),
        new SavingsBehaviour(),
        new CardBehaviour(),
        new GrowthBehaviour(),
    ];
}
