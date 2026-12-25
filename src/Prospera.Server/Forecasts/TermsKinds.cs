using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Forecasts;

/// <summary>What an account's kind means to the forecast.</summary>
internal static class TermsKinds
{
    /// <summary>The terms an account of this kind takes; null when there is nothing to know about it.</summary>
    public static TermsKind? Terms(this AccountKind kind) => kind switch
    {
        AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan => TermsKind.Loan,
        AccountKind.Savings => TermsKind.Savings,
        AccountKind.CreditCard => TermsKind.Card,
        AccountKind.Super or AccountKind.Shares or AccountKind.Property or AccountKind.Vehicle or AccountKind.OtherAsset => TermsKind.Growth,
        _ => null,
    };

    /// <summary>Whether it holds cash that a loan or card can be paid from.</summary>
    public static bool HoldsCash(this AccountKind kind) => kind is AccountKind.Transaction or AccountKind.Savings or AccountKind.Offset;
}
