using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;

namespace Prospera.IntegrationTests;

/// <summary>The demo data tool against a real server and the mock sign-in, with a database of its own for each test.</summary>
public sealed class DemoDataTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
{
    private static readonly DateOnly LeapDay = new(2028, 2, 29);

    private readonly string alex = ProsperaFixture.NewSubject();
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("prospera-demo-");
    private readonly StringWriter output = new();
    private ProsperaFactory factory = null!;
    private HttpClient api = null!;

    public async ValueTask InitializeAsync()
    {
        factory = fixture.OnNewDatabase(LeapDay);
        api = await fixture.ApiClientAsync(factory, ProsperaRoles.Member, alex);
    }

    public async ValueTask DisposeAsync()
    {
        api.Dispose();
        await factory.DisposeAsync();
        folder.Delete(true);
    }

    private Task<Person> SignInOnceAsync() => api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Example" });

    private async Task<int> LoadAsync(HttpClient? server = null, string? authority = null)
    {
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var direct = factory.CreateClient();
        var options = Options.Parse(["load", "--as", alex, "--server", "http://localhost", "--authority", authority ?? fixture.Issuer, "--out", folder.FullName, "--today", "2028-02-29"], TimeProvider.System);
        return await DemoProgram.RunAsync(options, provider, server ?? direct, output, TestContext.Current.CancellationToken);
    }

    private Task<T> GetAsync<T>(string url) where T : Google.Protobuf.IMessage, new() => api.CallAsync<T>(HttpMethod.Get, url);

    [Fact]
    public async Task Loads_a_household_that_reads_back_as_meant()
    {
        await SignInOnceAsync();

        // The tool's own read-back is part of this: every balance, statement, category, transfer, net worth and the draft.
        Assert.True(await LoadAsync() == 0, output.ToString());

        var people = (await GetAsync<ListPeopleResponse>("/prospera/v1/people")).People;
        Assert.Equal(["Alex Example", "Sam"], people.Select(p => p.DisplayName));
        Assert.False(people[1].HasSignIn);

        var accounts = (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true")).Accounts;
        Assert.Equal(23, accounts.Count);
        Assert.Contains(accounts, a => a.Name == "Alex everyday");
        Assert.NotNull(accounts.Single(a => a.Name == "Old saver").ClosedOn);
        var worth = await GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth");
        Assert.Equal(accounts.Sum(a => a.BalanceCents), worth.Household.NetCents);
        Assert.Contains(worth.Accounts, a => a.ValueIsOld);

        var history = (await GetAsync<GetNetWorthHistoryResponse>("/prospera/v1/net-worth/history?range=HISTORY_RANGE_ALL")).Points;
        Assert.True(history.Count >= 18);
        // The van's accounts, half a year in, are all that was opened after the first day.
        Assert.Equal(VanMoney.All.Length, Assert.Single(history.Skip(1), p => p.AddedAccountIds.Count > 0).AddedAccountIds.Count);

        var suggestions = (await GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest")).Suggestions;
        Assert.Contains(suggestions, s => s.Unambiguous);
        Assert.Equal(4, suggestions.Count(s => !s.Unambiguous && s.Outgoing.AmountCents == -200_00));

        var draft = Assert.Single((await GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports, i => i.State == ImportState.Draft);
        var preview = await GetAsync<ImportPreview>($"/prospera/v1/imports/{draft.Id}/preview");
        Assert.Equal(new ImportCounts { NewRows = 6, AlreadyImported = 3, PossibleDuplicates = 1 }, preview.Counts);
        Assert.Equal("Plumber, blocked drain", preview.Rows.Single(r => r.State == ImportRowState.PossibleDuplicate).Similar.Description);
        Assert.True(File.Exists(Path.Combine(folder.FullName, "joint-everyday-latest.csv")));

        // And a second load adds nothing to it.
        await Assert.ThrowsAsync<RefusedException>(() => LoadAsync());
        Assert.Equal(23, (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true")).Accounts.Count);
    }

    [Fact]
    public async Task Loads_into_a_home_whose_weeks_start_on_another_day()
    {
        await SignInOnceAsync();
        await api.CallAsync<WeekStart>(HttpMethod.Put, "/prospera/v1/budget-week", new ChangeWeekStartRequest { Starts = Google.Type.DayOfWeek.Sunday });

        Assert.True(await LoadAsync() == 0, output.ToString());

        var budgets = (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets;
        Assert.All(budgets, b => Assert.Equal((DayOfWeek.Sunday, 1u), (new DateOnly(b.StartWeek.Year, b.StartWeek.Month, b.StartWeek.Day).DayOfWeek, b.WeekNumber)));
        Assert.NotEmpty((await GetAsync<ListEnvelopesResponse>($"/prospera/v1/budgets/{budgets[0].Id}/envelopes")).Envelopes);
    }

    [Fact]
    public async Task Uses_both_people_when_there_are_two()
    {
        await SignInOnceAsync();
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Kim" });

        Assert.True(await LoadAsync() == 0, output.ToString());

        Assert.Equal(2, (await GetAsync<ListPeopleResponse>("/prospera/v1/people")).People.Count);
        Assert.Contains((await GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts, a => a.Name == "Kim's super");
    }

    [Fact]
    public async Task Refuses_when_a_closed_account_exists_and_writes_nothing()
    {
        var me = await SignInOnceAsync();
        var account = await api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = "Mine", Kind = AccountKind.Savings, OpeningDate = Household.Day(2026, 1, 1), Owners = { new AccountOwner { PersonId = me.Id, BasisPoints = 10000 } },
        });
        await api.CallAsync<Account>(HttpMethod.Post, $"/prospera/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version });

        Assert.Contains("already has accounts", (await Assert.ThrowsAsync<RefusedException>(() => LoadAsync())).Message);

        Assert.Single((await GetAsync<ListPeopleResponse>("/prospera/v1/people")).People);
        Assert.Empty((await GetAsync<ListRulesResponse>("/prospera/v1/rules")).Rules);
    }

    [Fact]
    public async Task Refuses_a_sign_in_without_a_person()
    {
        Assert.Contains("isn't linked to a person", (await Assert.ThrowsAsync<RefusedException>(() => LoadAsync())).Message);
        Assert.Empty((await GetAsync<ListPeopleResponse>("/prospera/v1/people")).People);
    }

    [Fact]
    public async Task Refuses_a_server_that_rejects_the_mock_token()
    {
        await SignInOnceAsync();

        // The mock provider answers for any issuer name, and this server trusts only its own.
        var refusal = await Assert.ThrowsAsync<RefusedException>(() => LoadAsync(authority: fixture.Issuer.Replace("/foyer", "/another", StringComparison.Ordinal)));

        Assert.Contains("may hold real data", refusal.Message);
        Assert.Empty((await GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts);
    }

    [Fact]
    public async Task Says_what_was_loaded_when_the_connection_fails_half_way()
    {
        await SignInOnceAsync();
        using var failing = factory.CreateDefaultClient(new FailsAfter(writes: 90));

        Assert.Equal(1, await LoadAsync(failing));

        var said = output.ToString();
        Assert.Contains("stopped half-way, while importing bank files", said);
        Assert.Contains("16 accounts", said);
        Assert.Contains("fresh, empty database", said);
        Assert.DoesNotContain("every balance agrees", said);
    }

    private sealed class FailsAfter(int writes) : DelegatingHandler
    {
        private int left = writes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.Method != HttpMethod.Get && left-- <= 0 ? throw new HttpRequestException("The network is down.") : base.SendAsync(request, cancellationToken);
    }
}
