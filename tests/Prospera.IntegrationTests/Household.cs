using Google.Protobuf;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Date = Google.Type.Date;

namespace Prospera.IntegrationTests;

/// <summary>
/// People of a test's own, with a signed-in client, and short ways to set up their accounts. Other tests' data is in the same
/// database, so a test looks only at what belongs to its own people and accounts.
/// </summary>
internal sealed class Household : IDisposable
{
    public required HttpClient Client { get; init; }
    /// <summary>The person signed in.</summary>
    public required Person Alex { get; init; }
    /// <summary>Someone added after Alex, without a sign-in.</summary>
    public required Person Sam { get; init; }

    /// <param name="fixture">What signs them in.</param>
    /// <param name="factory">The host to use instead of the fixture's own.</param>
    /// <param name="subject">Alex's sign-in, when the test signs in to the pages with it too.</param>
    public static async Task<Household> CreateAsync(ProsperaFixture fixture, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? factory = null, string? subject = null)
    {
        var client = await fixture.ApiClientAsync(factory ?? fixture.Factory, ProsperaRoles.Member, subject ?? ProsperaFixture.NewSubject());
        return new Household
        {
            Client = client,
            Alex = await client.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = ProsperaFixture.NewSubject("Alex") }),
            Sam = await client.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = ProsperaFixture.NewSubject("Sam") }),
        };
    }

    public void Dispose() => Client.Dispose();

    public static Date Day(int year, int month, int day) => new() { Year = year, Month = month, Day = day };

    /// <summary>A request for an account Alex owns alone, opened on 1 January 2026.</summary>
    public CreateAccountRequest NewAccount(AccountKind kind = AccountKind.Transaction, long opening = 0) => new()
    {
        Name = "Test account",
        Kind = kind,
        OpeningDate = Day(2026, 1, 1),
        OpeningBalanceCents = opening,
        Owners = { new AccountOwner { PersonId = Alex.Id, BasisPoints = 10000 } },
    };

    /// <summary>The same, owned half each with Sam.</summary>
    public CreateAccountRequest NewJointAccount(AccountKind kind = AccountKind.Transaction, long opening = 0)
    {
        var request = NewAccount(kind, opening);
        request.Owners.Clear();
        request.Owners.Add(new AccountOwner { PersonId = Alex.Id, BasisPoints = 5000 });
        request.Owners.Add(new AccountOwner { PersonId = Sam.Id, BasisPoints = 5000 });
        return request;
    }

    public Task<Account> AddAsync(CreateAccountRequest request) => PostAsync<Account>("/prospera/v1/accounts", request);

    public Task<Account> AddAsync(AccountKind kind = AccountKind.Transaction, long opening = 0) => AddAsync(NewAccount(kind, opening));

    public Task<Account> AccountAsync(string id) => GetAsync<Account>($"/prospera/v1/accounts/{id}");

    /// <summary>A request that changes nothing about the account; tests alter it.</summary>
    public static UpdateAccountRequest Edit(Account account) => new()
    {
        Id = account.Id,
        Version = account.Version,
        Name = account.Name,
        Institution = account.Institution,
        Kind = account.Kind,
        LastFour = account.LastFour,
        Source = account.Source,
        OpeningDate = account.OpeningDate,
        OpeningBalanceCents = account.OpeningBalanceCents,
        Owners = { account.Owners },
    };

    public Task<Account> CloseAsync(Account account) =>
        PostAsync<Account>($"/prospera/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version });

    public Task<RecordedValue> RecordAsync(Account account, Date date, long cents) =>
        PutAsync<RecordedValue>($"/prospera/v1/accounts/{account.Id}/values", new RecordValueRequest { Date = date, AmountCents = cents });

    public Task<Transaction> SpendAsync(Account account, Date date, long cents, string description = "Corner store", string categoryId = "") =>
        PostAsync<Transaction>("/prospera/v1/transactions", new CreateTransactionRequest
        {
            AccountId = account.Id, Date = date, AmountCents = cents, Description = description, CategoryId = categoryId,
        });

    /// <summary>The request that removes an import as it stands now.</summary>
    public async Task<UndoImportRequest> RemovalAsync(Import import, bool shared = false, bool reopen = false)
    {
        var seen = await GetAsync<GetImportResponse>($"/prospera/v1/imports/{import.Id}");
        var token = shared && seen.RemovingAllPlanToken.Length > 0 ? seen.RemovingAllPlanToken : seen.PlanToken;
        return new() { RemoveShared = shared, ReopenAccount = reopen, PlanToken = token };
    }

    public async Task<Import> RemoveImportAsync(Import import, bool shared = false, bool reopen = false) =>
        await PostAsync<Import>($"/prospera/v1/imports/{import.Id}:undo", await RemovalAsync(import, shared, reopen));

    public async Task<IReadOnlyList<Transaction>> TransactionsAsync(Account account) =>
        (await GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}")).Transactions;

    /// <summary>The transaction as it is now.</summary>
    public async Task<Transaction> ReadAsync(Transaction transaction) =>
        (await GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={transaction.AccountId}")).Transactions.Single(t => t.Id == transaction.Id);

    public Task<Category> AddCategoryAsync(CategoryKind kind = CategoryKind.Spending) =>
        PostAsync<Category>("/prospera/v1/categories", new CreateCategoryRequest { Name = Guid.NewGuid().ToString("N"), Group = "Test", Kind = kind });

    public async Task<IReadOnlyList<Change>> ChangesAsync(string recordId) =>
        (await GetAsync<ListChangesResponse>($"/prospera/v1/changes?record_id={recordId}")).Changes;

    public Task<T> GetAsync<T>(string url) where T : IMessage, new() => Client.CallAsync<T>(HttpMethod.Get, url);
    public Task<T> PostAsync<T>(string url, IMessage body) where T : IMessage, new() => Client.CallAsync<T>(HttpMethod.Post, url, body);
    public Task<T> PutAsync<T>(string url, IMessage body) where T : IMessage, new() => Client.CallAsync<T>(HttpMethod.Put, url, body);
    public Task<HttpResponseMessage> PostRawAsync(string url, IMessage body) => Client.CallRawAsync(HttpMethod.Post, url, body);
    public Task<HttpResponseMessage> PutRawAsync(string url, IMessage body) => Client.CallRawAsync(HttpMethod.Put, url, body);
    public Task<HttpResponseMessage> DeleteRawAsync(string url) => Client.CallRawAsync(HttpMethod.Delete, url);
}
