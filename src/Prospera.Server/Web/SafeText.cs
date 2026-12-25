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

    /// <summary>The accounts whose latest transaction is older than is usual for them. None while there is no figure to doubt.</summary>
    public static IReadOnlyList<AccountCash> Old(SafeToSpend safe) => View(safe) == SafeView.NotSetUp ? [] : [.. safe.Accounts.Where(a => a.RecordsOld)];

    /// <summary>In a line, why a figure may be wrong and what it leaves out; empty when there is nothing to say.</summary>
    public static string Doubts(SafeToSpend safe)
    {
        List<string> wrong = [];
        if (Old(safe).Count > 0) wrong.Add("old balances");
        if (safe.Missed.Count > 0 && View(safe) != SafeView.NotSetUp) wrong.Add(safe.Missed.Count == 1 ? "a missed bill" : $"{safe.Missed.Count} missed bills");
        List<string> all = [];
        if (wrong.Count > 0) all.Add($"May be wrong: {string.Join(" and ", wrong)}.");
        if (safe.OnClosedAccounts.Count is > 0 and var closed) all.Add($"Leaves out {(closed == 1 ? "1 item on a closed account" : $"{closed} items on closed accounts")}.");
        return string.Join(' ', all);
    }

    /// <summary>"Thursday 31 December".</summary>
    public static string LongDay(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    public static string Kind(RecurringKind kind) => kind switch { RecurringKind.Income => "Income", RecurringKind.Bill => "Bill", _ => "Transfer" };
}
