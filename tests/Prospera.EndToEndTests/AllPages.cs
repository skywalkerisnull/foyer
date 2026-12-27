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
    public static IReadOnlyList<string> Addresses(string account, string draft, string envelope, string scenario, string holding, string payment, string person, string goal, string change)
    {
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
        };
        var all = typeof(Program).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template)
            .Where(t => t != "/choose").Select(t => addresses.GetValueOrDefault(t, t)).Append("/no-such-page").ToList();
        Assert.DoesNotContain(all, u => u.Contains('{', StringComparison.Ordinal));
        return all;
    }
}
