using System.Globalization;
using Google.Type;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The accounts, people and categories that a list of transactions refers to by id.</summary>
public sealed class HouseholdNames
{
    private readonly Dictionary<string, Account> accounts;
    private readonly Dictionary<string, Category> categories;

    private HouseholdNames(IReadOnlyList<Account> accounts, IReadOnlyList<Person> people, IReadOnlyList<Category> categories)
    {
        (Accounts, People, Categories) = (accounts, people, categories);
        this.accounts = accounts.ToDictionary(a => a.Id);
        this.categories = categories.ToDictionary(c => c.Id);
    }

    /// <summary>Every account, closed ones too.</summary>
    public IReadOnlyList<Account> Accounts { get; }
    public IReadOnlyList<Person> People { get; }
    /// <summary>Every category, archived ones too.</summary>
    public IReadOnlyList<Category> Categories { get; }

    /// <summary>Open accounts that hold transactions.</summary>
    public IEnumerable<Account> TransactionAccounts => Accounts.Where(a => a.ClosedOn is null && a.Source == BalanceSource.Transactions);

    /// <summary>Open accounts whose balance is a recorded value, so a transfer to or from one has a single transaction.</summary>
    public IEnumerable<Account> ValueAccounts => Accounts.Where(a => a.ClosedOn is null && a.Source == BalanceSource.Values);

    public static async Task<HouseholdNames> LoadAsync(ProsperaApiClient api, CancellationToken ct = default)
    {
        var (accounts, people, categories) = (api.ListAccountsAsync(includeClosed: true, ct), api.ListPeopleAsync(ct), api.ListCategoriesAsync(includeArchived: true, ct));
        await Task.WhenAll(accounts, people, categories);
        return new(await accounts, await people, await categories);
    }

    public Account? Account(string id) => accounts.GetValueOrDefault(id);

    public string AccountName(string id) => Account(id)?.Name ?? "Another account";

    public Category? Category(string id) => categories.GetValueOrDefault(id);

    public bool IsOpen(string accountId) => Account(accountId) is { ClosedOn: null };

    /// <summary>A person's place, from 1, which gives their colour.</summary>
    public int OrderOf(string personId) => People.Index().FirstOrDefault(p => p.Item.Id == personId, (-1, null!)).Index + 1;
}

/// <summary>Bank dates in the words of the pages.</summary>
internal static class DayText
{
    public static DateOnly ToDay(this Date date) => new(date.Year, date.Month, date.Day);

    /// <summary>For a date input: <c>2026-12-25</c>.</summary>
    public static string ForInput(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary><c>25 Dec 2026</c>.</summary>
    public static string Short(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>Friday 25 December</c>, with the year when it isn't this one.</summary>
    public static string Heading(DateOnly day, DateOnly today) => day.ToString(day.Year == today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy", CultureInfo.InvariantCulture);
}

internal static class TransactionSearch
{
    /// <summary>
    /// One transaction, by its id and date, which is how a page's address names it: the API lists transactions but doesn't get
    /// one. Null when it isn't there.
    /// </summary>
    public static async Task<Transaction?> FindTransactionAsync(this ProsperaApiClient api, string id, Date day, CancellationToken ct = default)
    {
        var request = new ListTransactionsRequest { From = day, To = day };
        while (true)
        {
            var page = await api.ListTransactionsAsync(request, ct);
            if (page.Transactions.FirstOrDefault(t => t.Id == id) is { } row) return row;
            if (page.NextPageToken.Length == 0) return null;
            request.PageToken = page.NextPageToken;
        }
    }
}
