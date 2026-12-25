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

    /// <summary>How old an account's latest transaction can be before the figure is doubted.</summary>
    private const int FreshDays = 7;

    /// <summary>The accounts nothing has been brought into for more than a week, and how many days that is. None while there is no figure to doubt.</summary>
    public static IReadOnlyList<(AccountCash Account, int Days)> Stale(SafeToSpend safe, IReadOnlyList<Account> accounts) =>
        View(safe) == SafeView.NotSetUp ? [] : [.. from cash in safe.Accounts
            let account = accounts.FirstOrDefault(a => a.Id == cash.AccountId)
            where account is { ClosedOn: null }
            let days = safe.AsAt.ToDay().DayNumber - (cash.LatestTransaction ?? account.OpeningDate).ToDay().DayNumber
            where days > FreshDays
            select (cash, days)];

    /// <summary>In a line, why a figure may be wrong and what it leaves out; empty when there is nothing to say.</summary>
    public static string Doubts(SafeToSpend safe, IReadOnlyList<Account> accounts)
    {
        List<string> wrong = [];
        if (Stale(safe, accounts).Count > 0) wrong.Add("old balances");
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
