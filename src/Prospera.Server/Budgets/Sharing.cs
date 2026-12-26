using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Budgets;

/// <summary>
/// Which budget a purchase is for, wherever it was paid. The first that says so decides: the purchase itself, its category, its
/// account, and otherwise the budget that owns the account. While shared spending is off, and before the day it starts, that last one always does.
/// </summary>
/// <param name="From">The Monday shared spending starts; null while it is off.</param>
/// <param name="BudgetByAccount">The budget each budget account is in.</param>
/// <param name="Starts">The day each budget starts. Nothing is for a budget before it, or it would be nobody's spending.</param>
/// <param name="ForAccounts">What is bought on an account is usually for, where someone has said.</param>
/// <param name="ForCategories">What spending in a category is for, where someone has said.</param>
/// <param name="Opening">What the household owed each person that day, by the person's budget; negative when they owed it.</param>
public sealed record Sharing(
    DateOnly? From, IReadOnlyDictionary<Guid, Guid> BudgetByAccount, IReadOnlyDictionary<Guid, DateOnly> Starts,
    IReadOnlyDictionary<Guid, Guid> ForAccounts, IReadOnlyDictionary<Guid, Guid> ForCategories, IReadOnlyDictionary<Guid, long> Opening)
{
    public bool IsOn => From is not null;

    /// <summary>The days on which what a purchase is for may change.</summary>
    public IEnumerable<DateOnly> Turns => From is { } from ? Starts.Values.Where(d => d > from).Append(from).Distinct() : [];

    /// <summary>The budget a purchase is for, and what said so. Its account must be in a budget. Not for income, which stays with its account.</summary>
    /// <param name="own">What the purchase itself says; null when nobody has.</param>
    public (Guid Budget, ForReason Why) Resolve(Guid accountId, Guid? categoryId, Guid? own, DateOnly date)
    {
        var owner = BudgetByAccount[accountId];
        if (!(From <= date)) return (owner, ForReason.Owner);
        var (budget, why) = own is { } said ? (said, ForReason.Purchase)
            : categoryId is { } category && ForCategories.TryGetValue(category, out var byCategory) ? (byCategory, ForReason.Category)
            : ForAccounts.TryGetValue(accountId, out var byAccount) ? (byAccount, ForReason.Account)
            : (owner, ForReason.Owner);
        return budget == owner || (Starts.TryGetValue(budget, out var start) && start <= date) ? (budget, why) : (owner, ForReason.Owner);
    }

    /// <summary>What a transaction itself says: a person's word before a payment's, and that before a rule's.</summary>
    public static Guid? OwnOf(TransactionEntity row) => row.ForChosenBy == ForSource.Person ? row.ForBudgetId : row.SettledFor ?? row.ForBudgetId;
}
