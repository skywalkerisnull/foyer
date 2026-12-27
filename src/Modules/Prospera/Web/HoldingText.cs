using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>What pages say about an account that money passes through, and what counting it in a budget does.</summary>
public static class HoldingText
{
    /// <summary>Where an account is counted in the budget or left out of it.</summary>
    public static string Page(string accountId) => $"/prospera/week/settings/accounts/{accountId}";

    /// <summary>What happens to its money in the budgets, one sentence for what goes in and one for what goes out.</summary>
    public static (string In, string Out) Counts(string account, bool inBudget) => inBudget
        ? ($"Moving money to {account} counts as nothing. It is still the budget's money.",
            $"What {account} pays counts on the day it is paid: a loan in the envelope that names the loan, a bill in the envelope with its category.")
        : ($"Moving money to {account} counts as spending on that day, in the envelope that names {account} or in none.",
            $"What {account} then pays, such as a loan or a bill, counts as nothing.");

    /// <summary>What a changed figure is of, such as <c>Not in an envelope</c>.</summary>
    /// <param name="envelopes">What the envelopes are called, by id.</param>
    public static string Figure(BudgetAccountChange change, IReadOnlyDictionary<string, string> envelopes) =>
        change.Kind == LineKind.Envelope ? envelopes.GetValueOrDefault(change.EnvelopeId, "An envelope") : BudgetText.Name(change.Kind);

    /// <summary>A figure as pages show it: spending is positive, and money back is said to be.</summary>
    public static string Amount(LineKind kind, long cents) => kind == LineKind.PaidBack && cents != 0 ? $"{MoneyText.Format(Math.Abs(cents))} {(cents > 0 ? "received" : "paid")}" : (IsIn(kind) ? cents : -cents) switch
    {
        >= 0 and var shown => MoneyText.Format(shown),
        var back => IsIn(kind) ? $"{MoneyText.Format(-back)} less" : $"{MoneyText.Format(-back)} back",
    };

    private static bool IsIn(LineKind kind) => kind is LineKind.Income or LineKind.ContributionIn or LineKind.PaidBy or LineKind.PaidBack;
}
