using Prospera.Contracts.V1;
using Prospera.Server.Data;

namespace Prospera.Server.Web;

/// <summary>How shared spending is told: whom a purchase was for, and who owes whom.</summary>
public static class SharingText
{
    public const string Page = "/prospera/settle";
    public const string Household = "Household";

    public static bool IsJoint(string budgetId) => budgetId == BudgetEntity.JointId.ToString();

    /// <summary>What a budget is called where something is said to be for it.</summary>
    public static string For(string budgetId, HouseholdNames names) => IsJoint(budgetId) ? Household : names.BudgetName(budgetId);

    /// <summary>"The household owes Sam $240.00", or the other way round when the figure is negative.</summary>
    public static string Owes(string debtorId, string creditorId, long cents, HouseholdNames names) => Owes(debtorId, creditorId, cents, names.BudgetName);

    public static string Owes(string debtorId, string creditorId, long cents, Func<string, string> name)
    {
        var (debtor, creditor) = cents >= 0 ? (debtorId, creditorId) : (creditorId, debtorId);
        var owing = IsJoint(debtor) ? "The household" : name(debtor);
        return $"{owing} owes {(IsJoint(creditor) ? "the household" : name(creditor))} {MoneyText.Format(Math.Abs(cents))}";
    }

    /// <summary>The sentence of <see cref="Owes(string, string, long, HouseholdNames)"/> without its amount, which stands beside it.</summary>
    public static string WhoOwes(Owed owed, HouseholdNames names)
    {
        var all = Owes(owed.OtherBudgetId, owed.BudgetId, owed.Cents, names);
        return all[..all.LastIndexOf(' ')];
    }

    /// <summary>The other one, in a sentence about a person's budget.</summary>
    public static string Them(Owed owed, HouseholdNames names) => IsJoint(owed.OtherBudgetId) ? "the household" : names.BudgetName(owed.OtherBudgetId);

    /// <summary>What decided whom it is for, in a few words.</summary>
    public static string Why(ForReason reason) => reason switch
    {
        ForReason.Purchase => "chosen here",
        ForReason.Rule => "by a rule",
        ForReason.Payment => "by the payment that settled it",
        ForReason.Category => "by its category",
        ForReason.Account => "by its account",
        _ => "whose account it is",
    };

    /// <summary>The budgets a tap offers: those the account isn't in, which on one person's account is the household alone.</summary>
    public static IEnumerable<Budget> Offered(Account account, string countsFor, HouseholdNames names) =>
        names.Budgets.Where(b => IsJoint(b.Id) ? account.Owners.Count == 1 : account.Owners.Count > 1 || (b.Id == countsFor && account.Owners[0].PersonId != b.PersonId));

    /// <summary>The budget an account's purchases are for when nothing says otherwise.</summary>
    public static string OwnerOf(Account account, HouseholdNames names) =>
        (account.Owners is [var one] ? names.Budgets.FirstOrDefault(b => b.PersonId == one.PersonId)?.Id : null) ?? BudgetEntity.JointId.ToString();
}
