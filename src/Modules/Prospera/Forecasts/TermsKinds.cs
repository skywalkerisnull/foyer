using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;

namespace Prospera.Server.Forecasts;

/// <summary>What an account's kind means to the forecast.</summary>
internal static class TermsKinds
{
    /// <summary>The terms an account of this kind takes; null when there is nothing to know about it.</summary>
    public static TermsKind? Terms(this AccountKind kind) => kind switch
    {
        AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan => TermsKind.Loan,
        // An offset account is paid interest on the days it isn't linked to a loan, if it has a rate. Nobody is asked for one.
        AccountKind.Savings or AccountKind.Offset => TermsKind.Savings,
        AccountKind.CreditCard => TermsKind.Card,
        AccountKind.Super or AccountKind.Shares or AccountKind.Property or AccountKind.Vehicle or AccountKind.OtherAsset => TermsKind.Growth,
        _ => null,
    };

    /// <summary>What the engine takes it for.</summary>
    public static AccountType PlanType(this AccountKind kind) => kind switch
    {
        AccountKind.Transaction => AccountType.Cash,
        AccountKind.Savings => AccountType.Savings,
        AccountKind.Offset => AccountType.Offset,
        AccountKind.CreditCard => AccountType.Card,
        AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan => AccountType.Loan,
        AccountKind.Super => AccountType.Super,
        AccountKind.Shares => AccountType.Shares,
        AccountKind.Property => AccountType.Property,
        AccountKind.Vehicle => AccountType.Vehicle,
        AccountKind.OtherAsset => AccountType.OtherAsset,
        _ => AccountType.OtherDebt,
    };

    /// <summary>Whether it holds cash that a loan or card can be paid from.</summary>
    public static bool HoldsCash(this AccountKind kind) => kind is AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset;
}
