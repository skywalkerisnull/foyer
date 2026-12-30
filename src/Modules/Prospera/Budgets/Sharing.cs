using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Budgets;

/// <summary>
/// Which budget a purchase is for, wherever it was paid. The first that says so decides: the purchase itself, its category, its
/// account, and otherwise the budget that owns the account. While shared spending is off, and before the day it starts, that last one always does.
/// </summary>
/// <param name="From">The day shared spending starts, the first of a week; null while it is off.</param>
/// <param name="BudgetByAccount">The budget each budget account is in.</param>
/// <param name="Starts">The day each budget starts. Nothing is for a budget before it, or it would be nobody's spending.</param>
/// <param name="ForAccounts">What is bought on an account is usually for, where someone has said.</param>
/// <param name="ForCategories">What spending in a category is for, where someone has said.</param>
/// <param name="Opening">What was owed that day already, by who owed whom, as <see cref="Pair"/> has them; negative when it was the other way round.</param>
public sealed record Sharing(
    DateOnly? From, IReadOnlyDictionary<Guid, Guid> BudgetByAccount, IReadOnlyDictionary<Guid, DateOnly> Starts,
    IReadOnlyDictionary<Guid, Guid> ForAccounts, IReadOnlyDictionary<Guid, Guid> ForCategories, IReadOnlyDictionary<(Guid Debtor, Guid Creditor), long> Opening)
{
    /// <summary>The budget of whoever owns an account, also one that is in no budget.</summary>
    public IReadOnlyDictionary<Guid, Guid> Owners { get; init; } = new Dictionary<Guid, Guid>();

    /// <summary>
    /// The account at the other end of a transfer when an assistant doesn't see which it is, and its budget. It is another budget's like any person's own, so money to or from it is what one budget gave
    /// another. The database has no such ids.
    /// </summary>
    internal static readonly Guid Unseen = Guid.Empty;

    public bool IsOn => From is not null;

    /// <summary>The days on which what a purchase is for may change.</summary>
    public IEnumerable<DateOnly> Turns => From is { } from ? Starts.Values.Where(d => d > from).Append(from).Distinct() : [];

    /// <summary>The budget a purchase is for, and what said so. Its account must be in a budget. Not for income, which stays with its account.</summary>
    /// <param name="own">What the purchase itself says; null when nobody has.</param>
    /// <param name="outside">
    /// The account at the other end, when it is a transfer to or from one in no budget. What an account is usually for says nothing about its owners moving
    /// their own money: paying a card that is for the household from one's own savings isn't the household's money.
    /// </param>
    public (Guid Budget, ForReason Why) Resolve(Guid accountId, Guid? categoryId, Guid? own, DateOnly date, Guid? outside = null)
    {
        var owner = BudgetByAccount[accountId];
        if (!(From <= date)) return (owner, ForReason.Owner);
        var (budget, why) = own is { } said ? (said, ForReason.Purchase)
            : categoryId is { } category && ForCategories.TryGetValue(category, out var byCategory) ? (byCategory, ForReason.Category)
            : ForAccounts.TryGetValue(accountId, out var byAccount) && !(outside is { } other && Owners.TryGetValue(other, out var theirs) && theirs == owner) ? (byAccount, ForReason.Account)
            : (owner, ForReason.Owner);
        return budget == owner || (Starts.TryGetValue(budget, out var start) && start <= date) ? (budget, why) : (owner, ForReason.Owner);
    }

    /// <summary>
    /// The same for a transfer to or from an account in no budget, and whose money that was when it was someone else's than the payer's or the budget's it
    /// is for: paying one person's card for the household from another's savings pays the first back, and is owed to the second from then on.
    /// </summary>
    public (Guid Budget, Guid? Funder) ResolveOutside(Guid accountId, Guid? own, DateOnly date, Guid outside)
    {
        var (budget, payer) = (Resolve(accountId, null, own, date, outside).Budget, BudgetByAccount[accountId]);
        return (budget, budget != payer && Owners.TryGetValue(outside, out var owner) && owner != budget && owner != payer && Starts.TryGetValue(owner, out var start) && start <= date ? owner : null);
    }

    /// <summary>Two budgets, always the same way round: the household as the one that owes.</summary>
    public static (Guid Debtor, Guid Creditor) Pair(Guid one, Guid two) => one == BudgetEntity.JointId || (two != BudgetEntity.JointId && one.CompareTo(two) < 0) ? (one, two) : (two, one);

    /// <summary>Every two budgets.</summary>
    public IEnumerable<(Guid Debtor, Guid Creditor)> Pairs => Starts.Keys.SelectMany(one => Starts.Keys.Where(two => one != two).Select(two => Pair(one, two))).Distinct().Order();

    /// <summary>What a transaction itself says: a person's word before a payment's, and that before a rule's.</summary>
    public static Guid? OwnOf(TransactionEntity row) => row.ForChosenBy == ForSource.Person ? row.ForBudgetId : row.SettledFor ?? row.ForBudgetId;
}
