using Prospera.Contracts.V1;
using Prospera.Server.Categories;
using Prospera.Server.Transactions;

namespace Prospera.Server.Web;

/// <summary>A rule that could be made from a transaction someone just put in a category.</summary>
/// <param name="Row">The transaction, with its new category.</param>
/// <param name="CategoryName">The category's name.</param>
/// <param name="AccountName">The name of the transaction's account.</param>
/// <param name="Text">The part of its description to look for.</param>
/// <param name="Matches">How many other transactions without a category have that text.</param>
public sealed record RuleSuggestion(Transaction Row, string CategoryName, string AccountName, string Text, int Matches)
{
    /// <summary>Null when the transaction has no category, or a rule already does this.</summary>
    public static async Task<RuleSuggestion?> ForAsync(ProsperaApiClient api, Transaction row, HouseholdNames names, CancellationToken ct = default)
    {
        if (names.Category(row.CategoryId) is not { Archived: false } category) return null;
        var description = MatchText.From(row.Description);
        var text = RuleText.Suggest(row.Description);
        var (rules, found) = (api.ListRulesAsync(ct), api.ListTransactionsAsync(new() { Uncategorised = true, RuleText = text, RuleMoneyBack = row.MoneyBack }, ct));
        await Task.WhenAll(rules, found);
        if ((await rules).Any(r => r.CategoryId == row.CategoryId && r.MoneyBack == row.MoneyBack && (r.AccountId.Length == 0 || r.AccountId == row.AccountId)
            && description.Contains(MatchText.From(r.Text), StringComparison.Ordinal))) return null;

        return new(row, category.Name, names.AccountName(row.AccountId), text, (await found).TotalCount);
    }
}
