using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Budgets;

/// <summary>What may make safe to spend wrong: old balances, bills never seen paid, and items on closed accounts.</summary>
public sealed partial class BudgetGrpcService
{
    private const int MissedDays = 35;

    /// <summary>Adds these to a figure already worked out, which they don't change.</summary>
    private async Task WarnAsync(Contracts.V1.SafeToSpend safe, BudgetScheme scheme, CancellationToken ct)
    {
        var (today, ours) = (clock.Today(), scheme.AccountIds);
        var latest = await db.Transactions.Where(t => ours.Contains(t.AccountId) && t.Date <= today)
            .GroupBy(t => t.AccountId).Select(g => new { g.Key, Date = g.Max(t => t.Date) }).ToDictionaryAsync(g => g.Key.ToString(), g => g.Date, ct);
        foreach (var account in safe.Accounts)
        {
            if (latest.TryGetValue(account.AccountId, out var day)) account.LatestTransaction = day.ToProto();
        }

        foreach (var due in await DuesAsync(scheme, today.AddDays(-MissedDays), today.AddDays(-1), ct))
        {
            if (due.State != OccurrenceState.Missed || due.Cents >= 0) continue;
            var missed = ToMessage(due);
            missed.Late = !due.OtherHasIt;
            safe.Missed.Add(missed);
        }

        safe.OnClosedAccounts.AddRange((await occurrences.ItemsAsync(ct)).Select(i => LeftOut(i, scheme, today)).OfType<Due>()
            .OrderBy(d => d.Date).ThenBy(d => d.Item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Item.Id).Select(d => ToMessage(d)));
    }

    /// <summary>The next date of an item that would go on if its accounts were open. Null for any other.</summary>
    private static Due? LeftOut(RecurringItemEntity item, BudgetScheme scheme, DateOnly today)
    {
        var before = today.AddDays(-1);
        if (item.Account.ClosedOn is null && item.OtherAccount?.ClosedOn is null || item.Schedule.NextAfter(before) is not null) return null;
        if (new Schedule(item.Frequency, item.FirstDue, item.LastDue).NextAfter(before) is not { } next) return null;
        return scheme.OfItem(item, next) is var (counted, cents) ? new(item, next, OccurrenceState.Due, counted, cents, null, false) : null;
    }
}
