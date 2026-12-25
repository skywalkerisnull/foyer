using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Infrastructure;

namespace Prospera.IntegrationTests;

/// <summary>
/// The tool's <c>extend</c> on a household that was loaded with its history only and used by hand since, on a later day. The
/// history here is what every earlier version of the tool loaded, for the same seed and day.
/// </summary>
[Collection(ProsperaCollection.Name)]
public sealed class DemoDataExtendTests(ProsperaFixture fixture) : IAsyncLifetime
{
    private static readonly DateOnly LoadedOn = new(2026, 12, 25);

    private readonly string alex = ProsperaFixture.NewSubject();
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("prospera-demo-");
    private Counter sent = new();
    private StringWriter output = new();
    private ProsperaFactory factory = null!;
    private WebApplicationFactory<Program>? later;
    private HttpClient api = null!;

    public async ValueTask InitializeAsync()
    {
        factory = fixture.OnNewDatabase(LoadedOn);
        api = await fixture.ApiClientAsync(factory, ProsperaRoles.Member, alex);
        await api.CallAsync<Person>(HttpMethod.Post, "/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Example" });
        // As a server without budgets answers, so only the history is loaded.
        using var withoutBudgets = factory.CreateDefaultClient(new WithoutBudgets());
        using var provider = new HttpClient();
        var options = Options.Parse(["load", "--as", alex, "--server", "http://localhost", "--authority", fixture.Issuer, "--today", "2026-12-25", "--out", folder.FullName], TimeProvider.System);
        Assert.True(await DemoProgram.RunAsync(options, provider, withoutBudgets, output, default) == 0, output.ToString());
        Assert.Contains("Run extend", output.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        api.Dispose();
        if (later is not null) await later.DisposeAsync();
        await factory.DisposeAsync();
        folder.Delete(true);
    }

    /// <summary>Moves the household to a later day.</summary>
    private async Task GoToAsync(DateOnly day)
    {
        later = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddSingleton(sp => new HouseholdClock(new Fixed(day), sp.GetRequiredService<IConfiguration>()))));
        api.Dispose();
        api = await fixture.ApiClientAsync(later, ProsperaRoles.Member, alex);
    }

    private async Task<int> ExtendAsync(string server = "http://localhost", DelegatingHandler? through = null)
    {
        output = new StringWriter();
        sent = new Counter();
        using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var client = (later ?? factory).CreateDefaultClient(through is null ? [sent] : [through, sent]);
        return await DemoProgram.RunAsync(Options.Parse(["extend", "--as", alex, "--server", server, "--authority", fixture.Issuer], TimeProvider.System), provider, client, output, TestContext.Current.CancellationToken);
    }

    private async Task<string> RefusedAsync(string server = "http://localhost")
    {
        var refusal = await Assert.ThrowsAsync<RefusedException>(() => ExtendAsync(server));
        Assert.Equal(0, sent.Writes);
        return refusal.Message;
    }

    private Task<T> GetAsync<T>(string url) where T : Google.Protobuf.IMessage, new() => api.CallAsync<T>(HttpMethod.Get, url);

    private async Task<Dictionary<string, Account>> AccountsAsync() => (await GetAsync<ListAccountsResponse>("/v1/accounts")).Accounts.ToDictionary(a => a.Name);

    private async Task<string> CategoryAsync(string name) => (await GetAsync<ListCategoriesResponse>("/v1/categories")).Categories.Single(c => c.Name == name).Id;

    private async Task<IReadOnlyList<Envelope>> EnvelopesAsync(string budgetId) => (await GetAsync<ListEnvelopesResponse>($"/v1/budgets/{budgetId}/envelopes")).Envelopes;

    private Task<RecurringItem> AddBillAsync(Account account, string name, string text, long cents, string categoryId) =>
        api.CallAsync<RecurringItem>(HttpMethod.Post, "/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = categoryId, AmountCents = cents, Frequency = Frequency.Monthly, FirstDue = Household.Day(2027, 1, 8), MatchText = text,
        });

    [Fact]
    public async Task This_week_shows_an_overspent_envelope_a_move_and_a_bill_it_is_short_for()
    {
        Assert.True(await ExtendAsync() == 0, output.ToString());

        var budgets = (await GetAsync<ListBudgetsResponse>("/v1/budgets")).Budgets;
        Assert.All(budgets, b => Assert.Equal(Household.Day(2026, 10, 26), b.StartWeek));
        var joint = budgets.Single(b => b.PersonId.Length == 0);
        var week = await GetAsync<BudgetPeriod>($"/v1/budgets/{joint.Id}/period");
        Assert.InRange(week.Envelopes.Single(e => e.Name == "Eating out").OverCents, 1_00, 100_00);
        Assert.Equal(-25_00, week.Envelopes.Single(e => e.Name == "Groceries").MovedCents);
        Assert.All(week.Envelopes.Where(e => e.Name != "Eating out"), e => Assert.True(e.LeftCents > 0, $"{e.Name} is at {e.LeftCents}."));

        // By the server's own rule for keeping up.
        var due = (await GetAsync<ListOccurrencesResponse>(
            $"/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=25&to.year=2027&to.month=12&to.day=24&budget_id={joint.Id}")).Occurrences.Where(o => o.State == OccurrenceState.Due).ToList();
        foreach (var envelope in (await EnvelopesAsync(joint.Id)).Where(e => e.Kind == EnvelopeKind.SetAside))
        {
            var bills = due.Where(o => o.PlannedCents < 0 && (envelope.CategoryIds.Contains(o.CategoryId) || envelope.AccountIds.Contains(o.OtherAccountId)))
                .Select(o => (new DateOnly(o.Due.Year, o.Due.Month, o.Due.Day), -o.PlannedCents)).ToList();
            var shortfall = EnvelopeLedger.Shortfall(week.Envelopes.Single(e => e.EnvelopeId == envelope.Id).LeftCents, envelope.WeeklyCents, LoadedOn, bills);
            if (envelope.Name != "Bills")
            {
                Assert.True(shortfall is null, $"{envelope.Name} is short.");
                continue;
            }

            Assert.Equal(new DateOnly(2027, 1, 17), shortfall!.Value.Due);
            Assert.InRange(shortfall.Value.Cents, 200_00, 240_00);
        }

        await AssertSafeToSpendIsBelievableAsync();

        var suggested = (await GetAsync<ListRecurringSuggestionsResponse>("/v1/recurring/suggestions")).Suggestions.Select(s => s.MatchText).ToList();
        Assert.Contains("STREAMBOX", suggested);
        Assert.Contains("TUNEFUL PREMIUM", suggested);
    }

    /// <summary>Enough to spend in every budget, and not a year and a half's savings.</summary>
    private async Task AssertSafeToSpendIsBelievableAsync()
    {
        foreach (var budget in (await GetAsync<ListBudgetsResponse>("/v1/budgets")).Budgets)
        {
            var safe = (await GetAsync<Contracts.V1.SafeToSpend>($"/v1/budgets/{budget.Id}/safeToSpend")).SafeCents;
            Assert.True(safe is > 300_00 and < 5_000_00, $"{(budget.PersonId.Length == 0 ? "Joint" : "Personal")} has {safe} safe to spend.\n{output}");
        }
    }

    [Theory]
    [InlineData("2026-12-26")]
    [InlineData("2026-12-28")]
    [InlineData("2027-01-06")]
    [InlineData("2027-01-12")]
    [InlineData("2027-01-31")]
    public async Task Days_later_it_adds_what_is_missing_to_a_household_changed_by_hand(string day)
    {
        await GoToAsync(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture));
        var accounts = await AccountsAsync();
        var me = (await GetAsync<GetMeResponse>("/v1/me")).Person;
        await api.CallAsync<Person>(HttpMethod.Post, $"/v1/people/{me.Id}:rename", new RenamePersonRequest { Id = me.Id, DisplayName = "Lexie", Version = me.Version });

        // Theirs: a bill in their own words, a repayment seen from the loan, and one that has nothing to do with the tool's.
        var broadband = await AddBillAsync(accounts["Joint everyday"], "The internet", "pingle broadband", -95_00, await CategoryAsync("Internet and phone"));
        var piano = await AddBillAsync(accounts["Alex everyday"], "Piano lessons", "PIANO", -80_00, await CategoryAsync("Activities"));
        var loan = await api.CallAsync<RecurringItem>(HttpMethod.Post, "/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Mortgage", Kind = RecurringKind.Transfer, AccountId = accounts["Home loan"].Id, OtherAccountId = accounts["Joint everyday"].Id, AmountCents = 3_300_00,
            Frequency = Frequency.Monthly, FirstDue = Household.Day(2027, 1, 1), MatchText = "REPAYMENT RECEIVED",
        });
        // A category moved to another group, a shop split, another sorted, a lunch added, the draft confirmed and the suggested transfers linked.
        var medical = (await GetAsync<ListCategoriesResponse>("/v1/categories")).Categories.Single(c => c.Name == "Medical");
        await api.CallAsync<Category>(HttpMethod.Put, $"/v1/categories/{medical.Id}", new UpdateCategoryRequest { Id = medical.Id, Version = medical.Version, Name = medical.Name, Group = "Wellbeing", Kind = medical.Kind });
        var shops = (await GetAsync<ListTransactionsResponse>($"/v1/transactions?account_id={accounts["Rewards card"].Id}&category_id={await CategoryAsync("Groceries")}")).Transactions;
        await api.CallAsync<Transaction>(HttpMethod.Post, $"/v1/transactions/{shops[0].Id}:split", new SplitTransactionRequest
        {
            Id = shops[0].Id, Version = shops[0].Version,
            Parts = { new SplitPart { AmountCents = shops[0].AmountCents + 12_00, CategoryId = shops[0].CategoryId }, new SplitPart { AmountCents = -12_00, CategoryId = await CategoryAsync("Eating out") } },
        });
        await api.CallAsync<CategoriseTransactionsResponse>(HttpMethod.Post, "/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { shops[1].Id }, CategoryId = await CategoryAsync("Gifts") });
        await api.CallAsync<Transaction>(HttpMethod.Post, "/v1/transactions", new CreateTransactionRequest
        {
            AccountId = accounts["Rewards card"].Id, Date = Household.Day(2026, 12, 26), AmountCents = -64_50, Description = "Boxing Day lunch", CategoryId = await CategoryAsync("Eating out"),
        });
        var draft = (await GetAsync<ListImportsResponse>("/v1/imports")).Imports.Single(i => i.State == ImportState.Draft);
        await api.CallAsync<Import>(HttpMethod.Post, $"/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Id = draft.Id, Version = draft.Version });
        await api.CallAsync<LinkUnambiguousTransfersResponse>(HttpMethod.Post, "/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        var before = await GetAsync<ListTransactionsResponse>("/v1/transactions");

        Assert.True(await ExtendAsync() == 0, output.ToString());

        // No history was added, and what was theirs is as it was, down to its version.
        Assert.Equal(before, await GetAsync<ListTransactionsResponse>("/v1/transactions"));
        var items = (await GetAsync<ListRecurringItemsResponse>("/v1/recurring")).Items;
        foreach (var theirs in new[] { broadband, piano, loan }) Assert.Equal(theirs.Version, items.Single(i => i.Id == theirs.Id).Version);
        Assert.Single(items, i => i.MatchText == "PINGLE BROADBAND");
        Assert.Single(items, i => i.AccountId == accounts["Home loan"].Id || i.OtherAccountId == accounts["Home loan"].Id);
        Assert.Contains(items, i => i.Name == "Alex's pay" && i.PersonId == me.Id);
        Assert.Contains("2 already there and left alone: Mortgage, The internet", output.ToString());

        // The envelopes were read back against today's week by the tool; these are what the page should show.
        var joint = (await GetAsync<ListBudgetsResponse>("/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        var week = await GetAsync<BudgetPeriod>($"/v1/budgets/{joint.Id}/period");
        Assert.All(week.Envelopes.Where(e => e.Name != "Eating out"), e => Assert.True(e.LeftCents > 0, $"{e.Name} is at {e.LeftCents}."));

        // After weeks with nothing imported, the envelopes hold money for bills nobody recorded as paid, and Joint is rightly short.
        if (day != "2027-01-31") await AssertSafeToSpendIsBelievableAsync();

        // A second time it finds the envelopes.
        Assert.Contains("Nothing was written, because these budgets already have envelopes: Joint (Groceries, ", await RefusedAsync());
    }

    [Fact]
    public async Task Names_every_account_it_cannot_find_and_writes_nothing()
    {
        var accounts = await AccountsAsync();
        var funds = Household.Edit(accounts["Index funds"]);
        funds.Name = "Shares";
        await api.CallAsync<Account>(HttpMethod.Put, $"/v1/accounts/{funds.Id}", funds);
        // Emptied into the rainy day account, then closed.
        var offset = accounts["Home offset"];
        await api.CallAsync<Transaction>(HttpMethod.Post, "/v1/transactions", new CreateTransactionRequest
        {
            AccountId = offset.Id, Date = Household.Day(2026, 12, 25), AmountCents = -offset.BalanceCents, Description = "Closing",
        });
        await api.CallAsync<Account>(HttpMethod.Post, $"/v1/accounts/{offset.Id}:close", new CloseAccountRequest { Version = (await AccountsAsync())["Home offset"].Version });

        var message = await RefusedAsync();

        Assert.Contains("\"Index funds\" is missing or has another name", message);
        Assert.Contains("\"Home offset\" is closed", message);
        Assert.Equal(0, sent.Budgets);
    }

    [Fact]
    public async Task Refuses_an_archived_category_and_a_server_elsewhere_without_yes()
    {
        Assert.Contains("--yes", await RefusedAsync("https://prospera.example"));
        // Not even asked, because asking makes the budgets.
        Assert.Equal(0, sent.Budgets);

        var fuel = (await GetAsync<ListCategoriesResponse>("/v1/categories")).Categories.Single(c => c.Name == "Fuel");
        await api.CallAsync<Category>(HttpMethod.Post, $"/v1/categories/{fuel.Id}:archive", new ArchiveCategoryRequest { Id = fuel.Id, Version = fuel.Version });
        Assert.Contains("\"Fuel\" is archived", await RefusedAsync());
    }

    [Fact]
    public async Task Refuses_when_an_envelope_exists_even_an_archived_one()
    {
        var joint = (await GetAsync<ListBudgetsResponse>("/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        var mine = await api.CallAsync<Envelope>(HttpMethod.Post, $"/v1/budgets/{joint.Id}/envelopes", new CreateEnvelopeRequest { BudgetId = joint.Id, Name = "Mine", Kind = EnvelopeKind.Spending, WeeklyCents = 10_00 });
        await api.CallAsync<Envelope>(HttpMethod.Post, $"/v1/envelopes/{mine.Id}:archive", new ArchiveEnvelopeRequest { Id = mine.Id, Version = mine.Version });

        Assert.Contains("Nothing was written, because these budgets already have envelopes: Joint (Mine, archived).", await RefusedAsync());

        Assert.Empty((await GetAsync<ListRecurringItemsResponse>("/v1/recurring")).Items);
    }

    [Fact]
    public async Task Stopping_before_the_envelopes_can_be_run_again()
    {
        Assert.Equal(1, await ExtendAsync(through: new FailsAfter(writes: 12)));
        Assert.Contains("stopped half-way, while adding recurring items", output.ToString());

        Assert.True(await ExtendAsync() == 0, output.ToString());

        var items = (await GetAsync<ListRecurringItemsResponse>("/v1/recurring")).Items;
        Assert.Equal(BudgetDesign.Recurring("Alex", "Sam").Count, items.Count);
        Assert.Equal(items.Count, items.Select(i => i.Name).Distinct().Count());
    }

    private sealed class Fixed(DateOnly day) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(day, new TimeOnly(2, 0), TimeSpan.Zero);
    }

    private sealed class Counter : DelegatingHandler
    {
        public int Writes { get; set; }
        public int Budgets { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get) Writes++;
            if (request.RequestUri!.AbsolutePath.StartsWith("/v1/budgets", StringComparison.Ordinal)) Budgets++;
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class WithoutBudgets : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.AbsolutePath.StartsWith("/v1/recurring", StringComparison.Ordinal) ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)) : base.SendAsync(request, cancellationToken);
    }

    private sealed class FailsAfter(int writes) : DelegatingHandler
    {
        private int left = writes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.Method != HttpMethod.Get && left-- <= 0 ? throw new HttpRequestException("The network is down.") : base.SendAsync(request, cancellationToken);
    }
}
