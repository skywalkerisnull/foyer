using System.Reflection;
using Microsoft.AspNetCore.Components;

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
    /// <param name="due">The address of one date a recurring item is due, which has the item's own before it; null when there is none.</param>
    public static IReadOnlyList<string> Addresses(string account, string draft, string envelope, string scenario, string holding, string payment, string person, string goal, string change, string transaction, string imported, string category, string rule, string? due = null)
    {
        var accountId = account.Split("/accounts/")[1];
        var item = due?[..due.LastIndexOf('/')] ?? "/recurring";
        // One with a parameter needs an address here.
        var addresses = new Dictionary<string, string>
        {
            ["/accounts/{id:guid}"] = account,
            ["/accounts/{id:guid}/interest"] = account + "/interest",
            ["/accounts/{id:guid}/reconcile"] = account + "/reconcile",
            ["/week/settings/accounts/{id:guid}"] = "/week/settings" + account,
            ["/import/{id:guid}"] = draft,
            ["/week/envelopes/{id:guid}"] = envelope,
            ["/whatif/{id:guid}"] = scenario,
            ["/shares/{account:guid}/{security:guid}"] = holding,
            ["/settle/payments/{id:guid}"] = payment,
            ["/people/{Id}/rename"] = person + "/rename",
            ["/people/{Id}/unlink"] = person + "/unlink",
            ["/people/{Id}/delete"] = person + "/delete",
            ["/goals/{id:guid}"] = goal,
            ["/goals/{id:guid}/amount"] = goal + "/amount",
            ["/goals/{id:guid}/edit"] = goal + "/edit",
            ["/goals/{id:guid}/delete"] = goal + "/delete",
            ["/forecast/assumptions/people/{personId}/deductions"] = $"/forecast/assumptions{person}/deductions",
            ["/whatif/{id:guid}/rename"] = scenario + "/rename",
            ["/whatif/{id:guid}/delete"] = scenario + "/delete",
            ["/whatif/{id:guid}/changes/add"] = scenario + "/changes/add",
            ["/whatif/{id:guid}/changes/{change:guid}/save"] = change + "/save",
            ["/whatif/{id:guid}/changes/{change:guid}/remove"] = change + "/remove",
            ["/error/{Status:int}"] = "/error/404",
            ["/week/envelopes/{id:guid}/move"] = envelope + "/move",
            ["/week/envelopes/{id:guid}/amount"] = envelope + "/amount",
            ["/week/envelopes/{id:guid}/edit"] = envelope + "/edit",
            ["/week/envelopes/{id:guid}/stop"] = envelope + "/stop",
            ["/week/settings/{budgetId:guid}/start"] = $"/week/settings/{Prospera.Server.Data.BudgetEntity.JointId}/start",
            ["/recurring/{id:guid}"] = item,
            ["/recurring/{id:guid}/{due}"] = due ?? item,
            ["/recurring/{id:guid}/edit"] = due is null ? item : item + "/edit",
            ["/recurring/{id:guid}/end"] = due is null ? item : item + "/end",
            ["/recurring/{id:guid}/delete"] = due is null ? item : item + "/delete",
            ["/transactions/{id:guid}"] = transaction,
            ["/transactions/{id:guid}/split"] = transaction + "/split",
            ["/transactions/{id:guid}/unsplit"] = transaction + "/unsplit",
            ["/transactions/{id:guid}/transfer"] = transaction + "/transfer",
            ["/transactions/{id:guid}/unlink"] = transaction + "/unlink",
            ["/transactions/{id:guid}/rule"] = transaction + "/rule",
            ["/transactions/{id:guid}/delete"] = transaction + "/delete",
            ["/transactions/value/{accountId:guid}"] = "/transactions/value/" + holding.Split("/shares/")[1].Split('/')[0],
            ["/transfers/{id:guid}/unlink"] = transaction.Replace("/transactions/", "/transfers/", StringComparison.Ordinal) + "/unlink",
            ["/transfers/{id:guid}/undo-missing"] = transaction.Replace("/transactions/", "/transfers/", StringComparison.Ordinal) + "/undo-missing",
            ["/import/{id:guid}/account"] = draft + "/account",
            ["/import/{id:guid}/new-account"] = draft + "/new-account",
            ["/import/{id:guid}/mapping"] = draft + "/mapping",
            ["/import/{id:guid}/undo"] = imported + "/undo",
            // What only some accounts have, such as days as an offset, says so here. PageCheckTests adds an address of each that has one.
            ["/accounts/{id:guid}/close"] = account + "/close",
            ["/accounts/{id:guid}/cover"] = account + "/cover",
            ["/accounts/{id:guid}/delete"] = account + "/delete",
            ["/accounts/{id:guid}/edit"] = account + "/edit",
            ["/accounts/{id:guid}/terms"] = account + "/terms",
            ["/accounts/{id:guid}/terms/remove"] = account + "/terms/remove",
            ["/accounts/{id:guid}/holdings/undo"] = account + "/holdings/undo",
            ["/accounts/{id:guid}/offset/add"] = account + "/offset/add",
            ["/accounts/{id:guid}/rate"] = account + "/rate",
            ["/accounts/{id:guid}/rental"] = account + "/rental",
            ["/accounts/{id:guid}/rental/remove"] = account + "/rental/remove",
            ["/accounts/{id:guid}/reopen"] = account + "/reopen",
            ["/accounts/{id:guid}/value"] = account + "/value",
            ["/accounts/{id:guid}/values"] = account + "/values",
            ["/accounts/{id:guid}/reconcile/add"] = account + "/reconcile/add",
            ["/accounts/{id:guid}/reconcile/change"] = account + "/reconcile/change",
            ["/accounts/{id:guid}/reconcile/discard"] = account + "/reconcile/discard",
            ["/accounts/{id:guid}/reconcile/undo"] = account + "/reconcile/undo",
            ["/accounts/{id:guid}/values/{date}/delete"] = account + "/values/2026-06-30/delete",
            ["/accounts/{id:guid}/offset/{loan:guid}/change"] = $"{account}/offset/{accountId}/change",
            ["/accounts/{id:guid}/offset/{loan:guid}/{index:int}/change"] = $"{account}/offset/{accountId}/0/change",
            ["/accounts/{id:guid}/offset/{loan:guid}/{index:int}/remove"] = $"{account}/offset/{accountId}/0/remove",
            ["/shares/{account:guid}/{security:guid}/price"] = holding + "/price",
            ["/shares/{account:guid}/{security:guid}/prices"] = holding + "/prices",
            ["/shares/{account:guid}/{security:guid}/security"] = holding + "/security",
            ["/shares/{account:guid}/{security:guid}/split"] = holding + "/split",
            ["/shares/{account:guid}/{security:guid}/prices/{date}/delete"] = holding + "/prices/2026-12-24/delete",
            ["/shares/{account:guid}/{security:guid}/splits/{date}/delete"] = holding + "/splits/2026-12-10/delete",
            ["/shares/{account:guid}/{security:guid}/entries/{entry:guid}/edit"] = $"{holding}/entries/{accountId}/edit",
            ["/shares/{account:guid}/{security:guid}/entries/{entry:guid}/delete"] = $"{holding}/entries/{accountId}/delete",
            ["/categories/{Id}/edit"] = category + "/edit",
            ["/categories/{Id}/archive"] = category + "/archive",
            ["/categories/{Id}/delete"] = category + "/delete",
            ["/rules/{Id}/edit"] = rule + "/edit",
            ["/rules/{Id}/delete"] = rule + "/delete",
        };
        var all = typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)
            .Where(t => t != "/choose").Select(t => addresses.GetValueOrDefault(t, t)).Append("/no-such-page").ToList();
        Assert.DoesNotContain(all, u => u.Contains('{', StringComparison.Ordinal));
        return all;
    }
}
