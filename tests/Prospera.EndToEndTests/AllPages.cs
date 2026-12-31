using System.Reflection;
using Microsoft.AspNetCore.Components;
using Prospera.Server;

namespace Prospera.EndToEndTests;

/// <summary>Every page there is, so that a new one is checked without being listed.</summary>
internal static class AllPages
{
    /// <summary>Each <c>@page</c> except /choose, which sends on anyone already linked, and an address that has none.</summary>
    /// <param name="account">The address of a loan's page.</param>
    /// <param name="draft">The address of a file being checked.</param>
    /// <param name="envelope">The address of an envelope's page.</param>
    /// <param name="scenario">The address of a what-if's page.</param>
    /// <param name="holding">The address of a holding's page.</param>
    /// <param name="payment">The address of the page of a payment to a card.</param>
    /// <param name="person">The address that a person's panels are under.</param>
    /// <param name="goal">The address of a goal on an envelope.</param>
    /// <param name="change">The address that a what-if's change is under.</param>
    /// <param name="transaction">The address of a transaction's panel, which its others are under.</param>
    /// <param name="imported">The address of a file that has gone in.</param>
    /// <param name="category">The address that a category's panels are under.</param>
    /// <param name="rule">The address that a rule's panels are under.</param>
    /// <param name="report">The address of a shares report being checked.</param>
    /// <param name="due">The address of one date a recurring item is due, which has the item's own before it; null when there is none.</param>
    /// <param name="feed">The address that a bank connection's panels are under; null when there is none.</param>
    /// <param name="fed">The address of an account at a bank; null when there is none.</param>
    public static IReadOnlyList<string> Addresses(string account, string draft, string envelope, string scenario, string holding, string payment, string person, string goal, string change, string transaction, string imported, string category, string rule, string report, string? due = null, string? feed = null, string? fed = null)
    {
        var accountId = account.Split("/prospera/accounts/")[1];
        var item = due?[..due.LastIndexOf('/')] ?? "/prospera/recurring";
        // One with a parameter needs an address here.
        var addresses = new Dictionary<string, string>
        {
            ["/prospera/accounts/{id:guid}"] = account,
            ["/prospera/accounts/{id:guid}/interest"] = account + "/interest",
            ["/prospera/accounts/{id:guid}/reconcile"] = account + "/reconcile",
            ["/prospera/week/settings/accounts/{id:guid}"] = "/prospera/week/settings/accounts/" + accountId,
            ["/prospera/import/{id:guid}"] = draft,
            ["/prospera/week/envelopes/{id:guid}"] = envelope,
            ["/prospera/whatif/{id:guid}"] = scenario,
            ["/prospera/shares/{account:guid}/{security:guid}"] = holding,
            ["/prospera/settle/payments/{id:guid}"] = payment,
            ["/prospera/people/{Id}/rename"] = person + "/rename",
            ["/prospera/people/{Id}/unlink"] = person + "/unlink",
            ["/prospera/people/{Id}/delete"] = person + "/delete",
            ["/prospera/goals/{id:guid}"] = goal,
            ["/prospera/goals/{id:guid}/amount"] = goal + "/amount",
            ["/prospera/goals/{id:guid}/edit"] = goal + "/edit",
            ["/prospera/goals/{id:guid}/delete"] = goal + "/delete",
            ["/prospera/forecast/assumptions/people/{personId}/deductions"] = $"/prospera/forecast/assumptions/people/{person.Split('/')[^1]}/deductions",
            ["/prospera/whatif/{id:guid}/rename"] = scenario + "/rename",
            ["/prospera/whatif/{id:guid}/delete"] = scenario + "/delete",
            ["/prospera/whatif/{id:guid}/changes/add"] = scenario + "/changes/add",
            ["/prospera/whatif/{id:guid}/changes/{change:guid}/save"] = change + "/save",
            ["/prospera/whatif/{id:guid}/changes/{change:guid}/remove"] = change + "/remove",
            ["/prospera/week/envelopes/{id:guid}/move"] = envelope + "/move",
            ["/prospera/week/envelopes/{id:guid}/amount"] = envelope + "/amount",
            ["/prospera/week/envelopes/{id:guid}/edit"] = envelope + "/edit",
            ["/prospera/week/envelopes/{id:guid}/stop"] = envelope + "/stop",
            ["/prospera/week/settings/{budgetId:guid}/start"] = $"/prospera/week/settings/{Prospera.Server.Data.BudgetEntity.JointId}/start",
            ["/prospera/recurring/{id:guid}"] = item,
            ["/prospera/recurring/{id:guid}/{due}"] = due ?? item,
            ["/prospera/recurring/{id:guid}/edit"] = due is null ? item : item + "/edit",
            ["/prospera/recurring/{id:guid}/end"] = due is null ? item : item + "/end",
            ["/prospera/recurring/{id:guid}/delete"] = due is null ? item : item + "/delete",
            ["/prospera/transactions/{id:guid}"] = transaction,
            ["/prospera/transactions/{id:guid}/split"] = transaction + "/split",
            ["/prospera/transactions/{id:guid}/unsplit"] = transaction + "/unsplit",
            ["/prospera/transactions/{id:guid}/transfer"] = transaction + "/transfer",
            ["/prospera/transactions/{id:guid}/unlink"] = transaction + "/unlink",
            ["/prospera/transactions/{id:guid}/refund"] = transaction + "/refund",
            ["/prospera/transactions/{id:guid}/rebate"] = transaction + "/rebate",
            ["/prospera/transactions/{id:guid}/rule"] = transaction + "/rule",
            ["/prospera/transactions/{id:guid}/delete"] = transaction + "/delete",
            ["/prospera/transactions/value/{accountId:guid}"] = "/prospera/transactions/value/" + holding.Split("/prospera/shares/")[1].Split('/')[0],
            ["/prospera/transfers/{id:guid}/unlink"] = transaction.Replace("/prospera/transactions/", "/prospera/transfers/", StringComparison.Ordinal) + "/unlink",
            ["/prospera/transfers/{id:guid}/undo-missing"] = transaction.Replace("/prospera/transactions/", "/prospera/transfers/", StringComparison.Ordinal) + "/undo-missing",
            ["/prospera/import/{id:guid}/account"] = draft + "/account",
            ["/prospera/import/{id:guid}/new-account"] = draft + "/new-account",
            ["/prospera/import/{id:guid}/mapping"] = draft + "/mapping",
            ["/prospera/import/{id:guid}/undo"] = imported + "/undo",
            ["/prospera/import/{id:guid}/undo-all"] = imported + "/undo-all",
            ["/prospera/import/shares/{id:guid}"] = report,
            ["/prospera/import/shares/{id:guid}/new-account"] = report + "/new-account",
            ["/prospera/import/shares/{id:guid}/undo"] = report + "/undo",
            // What only some accounts have, such as days as an offset, says so here. PageCheckTests adds an address of each that has one.
            ["/prospera/accounts/{id:guid}/balance"] = account + "/balance",
            ["/prospera/accounts/{id:guid}/close"] = account + "/close",
            ["/prospera/accounts/{id:guid}/cover"] = account + "/cover",
            ["/prospera/accounts/{id:guid}/delete"] = account + "/delete",
            ["/prospera/accounts/{id:guid}/edit"] = account + "/edit",
            ["/prospera/accounts/{id:guid}/terms"] = account + "/terms",
            ["/prospera/accounts/{id:guid}/terms/remove"] = account + "/terms/remove",
            ["/prospera/accounts/{id:guid}/holdings/undo"] = account + "/holdings/undo",
            ["/prospera/accounts/{id:guid}/offset/add"] = account + "/offset/add",
            ["/prospera/accounts/{id:guid}/rate"] = account + "/rate",
            ["/prospera/accounts/{id:guid}/rental"] = account + "/rental",
            ["/prospera/accounts/{id:guid}/rental/remove"] = account + "/rental/remove",
            ["/prospera/accounts/{id:guid}/reopen"] = account + "/reopen",
            ["/prospera/accounts/{id:guid}/value"] = account + "/value",
            ["/prospera/accounts/{id:guid}/values"] = account + "/values",
            ["/prospera/accounts/{id:guid}/reconcile/add"] = account + "/reconcile/add",
            ["/prospera/accounts/{id:guid}/reconcile/change"] = account + "/reconcile/change",
            ["/prospera/accounts/{id:guid}/reconcile/discard"] = account + "/reconcile/discard",
            ["/prospera/accounts/{id:guid}/reconcile/undo"] = account + "/reconcile/undo",
            ["/prospera/accounts/{id:guid}/values/{date}/delete"] = account + "/values/2026-06-30/delete",
            ["/prospera/accounts/{id:guid}/offset/{loan:guid}/change"] = $"{account}/offset/{accountId}/change",
            ["/prospera/accounts/{id:guid}/offset/{loan:guid}/{index:int}/change"] = $"{account}/offset/{accountId}/0/change",
            ["/prospera/accounts/{id:guid}/offset/{loan:guid}/{index:int}/remove"] = $"{account}/offset/{accountId}/0/remove",
            ["/prospera/shares/{account:guid}/{security:guid}/price"] = holding + "/price",
            ["/prospera/shares/{account:guid}/{security:guid}/prices"] = holding + "/prices",
            ["/prospera/shares/{account:guid}/{security:guid}/security"] = holding + "/security",
            ["/prospera/shares/{account:guid}/{security:guid}/split"] = holding + "/split",
            ["/prospera/shares/{account:guid}/{security:guid}/prices/{date}/delete"] = holding + "/prices/2026-12-24/delete",
            ["/prospera/shares/{account:guid}/{security:guid}/splits/{date}/delete"] = holding + "/splits/2026-12-10/delete",
            ["/prospera/shares/{account:guid}/{security:guid}/entries/{entry:guid}/edit"] = $"{holding}/entries/{accountId}/edit",
            ["/prospera/shares/{account:guid}/{security:guid}/entries/{entry:guid}/delete"] = $"{holding}/entries/{accountId}/delete",
            ["/prospera/bank-feeds/{id:guid}/key"] = feed is null ? "/prospera/bank-feeds" : feed + "/key",
            ["/prospera/bank-feeds/{id:guid}/remove"] = feed is null ? "/prospera/bank-feeds" : feed + "/remove",
            ["/prospera/bank-feeds/accounts/{id:guid}"] = fed ?? "/prospera/bank-feeds",
            ["/prospera/bank-feeds/accounts/{id:guid}/match"] = fed is null ? "/prospera/bank-feeds" : fed + "/match",
            ["/prospera/bank-feeds/accounts/{id:guid}/new"] = fed is null ? "/prospera/bank-feeds" : fed + "/new",
            ["/prospera/categories/{Id}/edit"] = category + "/edit",
            ["/prospera/categories/{Id}/archive"] = category + "/archive",
            ["/prospera/categories/{Id}/delete"] = category + "/delete",
            ["/prospera/rules/{Id}/edit"] = rule + "/edit",
            ["/prospera/rules/{Id}/delete"] = rule + "/delete",
        };
        var all = typeof(ProsperaModule).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)
            .Where(t => t != "/prospera/choose").Select(t => addresses.GetValueOrDefault(t, t)).Append("/prospera/no-such-page").ToList();
        Assert.DoesNotContain(all, u => u.Contains('{', StringComparison.Ordinal));
        return all;
    }
}
