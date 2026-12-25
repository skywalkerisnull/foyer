using System.Globalization;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What can be said about how much a budget can spend.</summary>
internal enum SafeView
{
    /// <summary>What can be spent until the next pay.</summary>
    Safe,
    /// <summary>What the accounts can spare over the five weeks, as no pay is known in them.</summary>
    Spare,
    /// <summary>No pay, nothing due and no envelopes: only what the accounts hold.</summary>
    NotSetUp,
}

/// <summary>Whether a budget's figure is safe to spend, and how it is said.</summary>
internal static class SafeText
{
    public static SafeView View(SafeToSpend safe) => safe.Basis switch
    {
        SafeToSpendBasis.NextPay => SafeView.Safe,
        SafeToSpendBasis.NoPay => SafeView.Spare,
        _ => SafeView.NotSetUp,
    };

    /// <summary>"Thursday 31 December".</summary>
    public static string LongDay(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    public static string Kind(RecurringKind kind) => kind switch { RecurringKind.Income => "Income", RecurringKind.Bill => "Bill", _ => "Transfer" };
}
