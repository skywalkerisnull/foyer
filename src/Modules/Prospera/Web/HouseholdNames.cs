using Google.Type;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The accounts, people and categories that a list of transactions refers to by id.</summary>
public sealed class HouseholdNames
{
    private readonly Dictionary<string, Account> accounts;
    private readonly Dictionary<string, Category> categories;

    internal HouseholdNames(IReadOnlyList<Account> accounts, IReadOnlyList<Person> people, IReadOnlyList<Category> categories, IReadOnlyList<Budget> budgets)
    {
        (Accounts, People, Categories, Budgets) = (accounts, people, categories, budgets);
        this.accounts = accounts.ToDictionary(a => a.Id);
        this.categories = categories.ToDictionary(c => c.Id);
    }

    /// <summary>Every account, closed ones too.</summary>
    public IReadOnlyList<Account> Accounts { get; }
    public IReadOnlyList<Person> People { get; }
    /// <summary>Every category, archived ones too.</summary>
    public IReadOnlyList<Category> Categories { get; }

    /// <summary>The joint budget, then each person's.</summary>
    public IReadOnlyList<Budget> Budgets { get; }

    /// <summary>Open accounts that hold transactions.</summary>
    public IEnumerable<Account> TransactionAccounts => Accounts.Where(a => a.ClosedOn is null && a.Source == BalanceSource.Transactions);

    /// <summary>Open accounts whose balance is a recorded value or what they hold, so a transfer to or from one has a single transaction.</summary>
    public IEnumerable<Account> ValueAccounts => Accounts.Where(a => a.ClosedOn is null && a.Source != BalanceSource.Transactions);

    /// <summary>Open accounts whose balance comes from what they hold.</summary>
    public IEnumerable<Account> HoldingAccounts => Accounts.Where(a => a.ClosedOn is null && a.Source == BalanceSource.Holdings);

    public static async Task<HouseholdNames> LoadAsync(ProsperaApiClient api, CancellationToken ct = default)
    {
        var (accounts, people, categories, budgets) = (api.ListAccountsAsync(includeClosed: true, ct), api.ListPeopleAsync(ct), api.ListCategoriesAsync(includeArchived: true, ct), api.ListBudgetsAsync(ct));
        await Task.WhenAll(accounts, people, categories, budgets);
        return new(await accounts, await people, await categories, await budgets);
    }

    /// <summary>The same household with other names, by id, for its accounts and people.</summary>
    internal HouseholdNames With(Func<IReadOnlyList<Account>, IReadOnlyDictionary<string, string>> accountNames, Func<IReadOnlyList<Person>, IReadOnlyDictionary<string, string>> peopleNames)
    {
        var (named, called) = (accountNames(Accounts), peopleNames(People));
        return new([.. Accounts.Select(a => new Account(a) { Name = named[a.Id] })], [.. People.Select(p => new Person(p) { DisplayName = called[p.Id] })], Categories, Budgets);
    }

    public Account? Account(string id) => accounts.GetValueOrDefault(id);

    public string AccountName(string id) => Account(id)?.Name ?? "Another account";

    public string PersonName(string id) => People.FirstOrDefault(p => p.Id == id)?.DisplayName ?? "Someone else";

    /// <summary>The name of the person a budget is, or "Joint".</summary>
    public string BudgetName(string id) => Budgets.FirstOrDefault(b => b.Id == id) is not { } budget ? "Another budget" : budget.PersonId.Length > 0 ? PersonName(budget.PersonId) : budget.Name;

    public Category? Category(string id) => categories.GetValueOrDefault(id);

    public bool IsOpen(string accountId) => Account(accountId) is { ClosedOn: null };

    /// <summary>A person's place, from 1, which gives their colour.</summary>
    public int OrderOf(string personId) => People.Index().FirstOrDefault(p => p.Item.Id == personId, (-1, null!)).Index + 1;
}
