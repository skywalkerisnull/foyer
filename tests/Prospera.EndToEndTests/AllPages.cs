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
