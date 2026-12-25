using Prospera.Contracts.V1;

namespace Prospera.Server.Accounts;

/// <summary>What follows from an account's kind.</summary>
internal static class AccountKinds
{
    /// <summary>Whether it is normally owed, so a balance is normally negative.</summary>
    public static bool IsDebt(this AccountKind kind) =>
        kind is AccountKind.CreditCard or AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan or AccountKind.OtherDebt;

    /// <summary>Where its balance can come from. Only loans have a choice.</summary>
    public static IReadOnlyList<BalanceSource> Sources(this AccountKind kind) => kind switch
    {
        AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset or AccountKind.CreditCard => [BalanceSource.Transactions],
        AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan => [BalanceSource.Transactions, BalanceSource.Values],
        _ => [BalanceSource.Values],
    };
}
