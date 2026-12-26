using Prospera.Contracts.V1;

namespace Prospera.Server.Accounts;

/// <summary>What follows from an account's kind.</summary>
internal static class AccountKinds
{
    /// <summary>Whether it is normally owed, so a balance is normally negative.</summary>
    public static bool IsDebt(this AccountKind kind) =>
        kind is AccountKind.CreditCard or AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan or AccountKind.OtherDebt;

    /// <summary>Whether it is money borrowed at once and repaid, which interest is charged inside.</summary>
    public static bool IsLoan(this AccountKind kind) => kind is AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan;

    /// <summary>Whether a goal can be measured on it: money that is held or a debt, but not a thing that is worth something.</summary>
    public static bool CanHaveGoal(this AccountKind kind) => kind is not (AccountKind.Unspecified or AccountKind.Property or AccountKind.Vehicle);

    /// <summary>Whether its balance may come from what it holds. A person turns that on for an account with "Track what this holds".</summary>
    public static bool CanHaveHoldings(this AccountKind kind) => kind == AccountKind.Shares;

    /// <summary>Where its balance can come from, as an account's form asks it. Only loans have a choice there.</summary>
    public static IReadOnlyList<BalanceSource> Sources(this AccountKind kind) => kind switch
    {
        AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset or AccountKind.CreditCard => [BalanceSource.Transactions],
        AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan => [BalanceSource.Transactions, BalanceSource.Values],
        _ => [BalanceSource.Values],
    };
}
