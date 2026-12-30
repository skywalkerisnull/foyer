using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prospera.Contracts.V1;
using Prospera.DemoData;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using EventKind = Prospera.Forecasting.EventKind;
using Forecaster = Prospera.Forecasting.Forecaster;

namespace Prospera.IntegrationTests;

/// <summary>
/// The tool's <c>extend</c> on a household that was loaded with its history only and used by hand since, on a later day. The
/// history here is what every earlier version of the tool loaded, for the same seed and day.
/// </summary>
public sealed class DemoDataExtendTests(ProsperaFixture fixture) : IClassFixture<ProsperaFixture>, IAsyncLifetime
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
        await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex Example" });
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
            s.AddSingleton(sp => new HouseholdClock(new Fixed(day), sp.GetRequiredService<Foyer.IZones>()))));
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

    private async Task<Dictionary<string, Account>> AccountsAsync() => (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts")).Accounts.ToDictionary(a => a.Name);

    private async Task<string> CategoryAsync(string name) => (await GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Name == name).Id;

    private async Task<IReadOnlyList<Envelope>> EnvelopesAsync(string budgetId) => (await GetAsync<ListEnvelopesResponse>($"/prospera/v1/budgets/{budgetId}/envelopes")).Envelopes;

    private Task<RecurringItem> AddBillAsync(Account account, string name, string text, long cents, string categoryId) =>
        api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = name, Kind = RecurringKind.Bill, AccountId = account.Id, CategoryId = categoryId, AmountCents = cents, Frequency = Frequency.Monthly, FirstDue = Household.Day(2027, 1, 8), MatchText = text,
        });

    /// <summary>Only while shared spending is on, so the first time adds everything else. The second adds the two accounts and leaves what was there as it was.</summary>
    [Fact]
    public async Task Card_payments_to_settle_are_added_once_shared_spending_is_on_and_change_nothing_else()
    {
        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Contains("Skipped the card payments to settle: shared spending is off.", output.ToString());
        var sharing = await GetAsync<SharedSpending>("/prospera/v1/sharing");
        await api.CallAsync<SharedSpending>(HttpMethod.Put, "/prospera/v1/sharing", new SetSharingRequest { Version = sharing.Version, Choice = new() { On = true, From = sharing.Earliest } });
        var accounts = await AccountsAsync();
        await GoToAsync(new(2027, 1, 20));

        Assert.True(await ExtendAsync() == 0, output.ToString());

        var after = await AccountsAsync();
        Assert.Equal(["Card money", "Weekend card"], after.Keys.Except(accounts.Keys).Order());
        Assert.All(accounts, a => Assert.Equal((a.Value.BalanceCents, a.Value.Version), (after[a.Key].BalanceCents, after[a.Key].Version)));
        Assert.Equal(0, after["Card money"].BalanceCents);
        var card = after["Weekend card"].Id;
        var payments = await GetAsync<ListCardPaymentsResponse>("/prospera/v1/cardPayments");
        Assert.Equal((151_11, SettledHow.Prospera), payments.Settled.Where(p => p.AccountId == card).Select(p => (p.AmountCents, p.How)).Single());
        Assert.Equal([(200_00L, 1, SettleDoubt.RoundAmount), (60_50L, 2, SettleDoubt.Unspecified)], payments.Waiting.Where(p => p.AccountId == card).Select(p => (p.AmountCents, p.SetCount, p.Doubt)));
        Assert.DoesNotContain(payments.Settled, p => p.AccountId != card);

        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
    }

    [Fact]
    public async Task Goals_on_envelopes_are_added_to_a_household_that_has_the_others()
    {
        Assert.True(await ExtendAsync() == 0, output.ToString());
        // One account has a finished statement and one under way, with a difference that a hint explains.
        var account = (await GetAsync<ListReconcileAccountsResponse>("/prospera/v1/reconciliations")).Accounts.Single(a => a.ReconciledTo is not null);
        var reconciliation = await GetAsync<AccountReconciliation>($"/prospera/v1/accounts/{account.AccountId}/reconciliation");
        Assert.Equal(0, Assert.Single(reconciliation.Finished).DifferenceCents);
        Assert.NotEqual(0, reconciliation.Open.DifferenceCents);
        Assert.Contains(reconciliation.Hints, h => h.Kind == HintKind.UntickExact);
        var goals = (await GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress")).Goals;
        Assert.Equal(["Emergency fund", "Trip to Japan", "Clear the car loan", "New kitchen", "Two weeks away"], goals.Select(g => g.Goal.Name));
        var saving = goals.Where(g => g.Goal.EnvelopeId.Length > 0).ToList();
        Assert.Equal(2, saving.Count);
        // One of each is worth looking at: some of the way there, and one that needs more a week.
        Assert.All(saving, g => Assert.InRange(g.ProgressBp, 500, 9_500));
        Assert.Equal([GoalStatus.Behind, GoalStatus.OnTrack], saving.Select(g => g.Status));

        // As a household extended before envelopes could have goals.
        foreach (var goal in saving) await api.CallRawAsync(HttpMethod.Delete, $"/prospera/v1/goals/{goal.Goal.Id}");
        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(2, sent.Writes);
        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
    }

    [Fact]
    public async Task Index_funds_change_over_to_holdings_that_were_worth_the_same()
    {
        var before = await WorthAsync();
        var start = (await GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{(await AccountsAsync())["Index funds"].Id}/values")).Values.MinBy(v => (v.Date.Year, v.Date.Month, v.Date.Day))!;
        Assert.True(await ExtendAsync() == 0, output.ToString());

        var account = (await AccountsAsync())["Index funds"];
        Assert.Equal(BalanceSource.Holdings, account.Source);
        var all = await GetAsync<ListHoldingsResponse>("/prospera/v1/holdings");
        Assert.Equal(["KSTR1", "TSAU1", "TSWD1"], all.Holdings.Select(h => h.Security.Code).Order());
        Assert.Equal(account.BalanceCents, all.Total.WorthCents);
        Assert.Equal(all.Total.WorthCents, all.Holdings.Sum(h => h.Parts.Sum(p => p.WorthCents)));
        // On the day the values start, the holdings come to the same.
        var first = (await GetAsync<GetHoldingHistoryResponse>("/prospera/v1/holdings/history?period=HOLDING_PERIOD_ALL")).Points[0];
        Assert.Equal((start.Date, start.AmountCents), (first.Date, first.WorthCents));
        var after = await WorthAsync();
        Assert.All(before.Where(p => p.Key < new DateOnly(start.Date.Year, start.Date.Month, start.Date.Day)), p => Assert.Equal(p.Value, after[p.Key]));

        // The buys are the ones on the bank statement, to the cent.
        var entries = (await GetAsync<ListEntriesResponse>("/prospera/v1/holdings/entries")).Entries;
        var bank = (await GetAsync<ListTransactionsResponse>("/prospera/v1/transactions?search=TALLOW%20STREET%20INVEST%20PURCHASE&page_size=200")).Transactions;
        Assert.NotEmpty(bank);
        Assert.All(entries.Where(e => e.Kind == HoldingEntryKind.Buy), e => Assert.Contains(bank, t => t.Date.Equals(e.Date) && t.AmountCents == -e.AmountCents));
        Assert.Contains(entries, e => e.Kind == HoldingEntryKind.Dividend);
        Assert.Contains(entries, e => e.Kind == HoldingEntryKind.Reinvested);

        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
    }

    [Fact]
    public async Task Two_old_loans_are_added_and_change_nothing_else()
    {
        // A household that has everything else, as one extended before there was an interest check.
        Assert.True(await ExtendAsync(through: new Without("/interestCheck")) == 0, output.ToString());
        Assert.Contains("this Prospera doesn't check interest yet", output.ToString());
        var (before, worth) = (await TodayAsync(), await WorthAsync());

        Assert.True(await ExtendAsync(through: new Without("/prospera/v1/flow")) == 0, output.ToString());

        Assert.Contains("Old car loan, closed 2026-06-01: 12 interest charges, overcharged $11.50 in all", output.ToString());
        foreach (var (was, now) in before.Zip(await TodayAsync())) Assert.Equal(was, now);

        // What was owed on each at a month's end, less what was in the offset, is all that net worth ever changed by. The first's figures are
        // from the script named in LoanInterestTests, and the second's were worked out the same way, apart from the tool.
        long[] owed = [11_000_00, 10_084_73, 9_165_18, 8_238_61, 7_302_93, 6_355_55, 5_400_35, 4_440_06, 3_473_26, 2_501_96, 1_522_00, 535_06];
        long[] renovation = [22_500_00, 21_133_29, 19_762_77, 18_384_12, 16_993_76, 15_598_67, 14_172_78, 12_725_32, 11_269_27, 9_801_55, 8_328_14, 6_845_54];
        var after = await WorthAsync();
        Assert.Equal(worth.Select(p => p.Key), after.Select(p => p.Key));
        Assert.Equal(owed.Zip(renovation, (car, other) => car + other - 6_000_00), worth.Where(p => p.Value != after[p.Key]).OrderBy(p => p.Key).Select(p => p.Value - after[p.Key]));
        Assert.All(worth.Where(p => p.Key >= new DateOnly(2026, 6, 1)), p => Assert.Equal(p.Value, after[p.Key]));

        // Closed, and checked all the same.
        var loan = (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true")).Accounts.Single(a => a.Name == "Old car loan");
        Assert.Equal((Household.Day(2026, 6, 1), 1), (loan.ClosedOn, loan.Owners.Count));
        var check = await GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{loan.Id}/interestCheck");
        Assert.Equal([84_73, 80_45, 73_43, 64_32, 52_62, 44_80, 39_71, 33_20, 28_70, 20_04, 13_06, 6_70], check.Charges.Select(c => c.ChargedCents));
        Assert.Equal([84_73, 80_45, 73_43, 57_17, 52_62, 44_80, 39_71, 33_20, 24_35, 20_04, 13_06, 6_70], check.Charges.Select(c => c.ExpectedCents));
        Assert.Equal([3, 8], check.Charges.Index().Where(c => c.Item.State == InterestChargeState.Out).Select(c => c.Index));
        Assert.Equal((InterestCauseKind.RateDate, 799, Household.Day(2025, 10, 1)), (check.Charges[3].Cause.Kind, check.Charges[3].Cause.RateBp, check.Charges[3].Cause.From));
        Assert.Null(check.Charges[8].Cause);
        Assert.Empty(check.Gaps);

        // The other's charges are right because its savings account counts from 14 November and not before.
        var all = (await GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true")).Accounts;
        check = await GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{all.Single(a => a.Name == "Old renovation loan").Id}/interestCheck");
        Assert.Equal([133_29, 129_48, 121_35, 109_64, 104_91, 74_11, 52_54, 43_95, 32_28, 26_59, 17_40, 9_04], check.Charges.Select(c => c.ChargedCents));
        Assert.All(check.Charges, c => Assert.Equal((InterestChargeState.Right, 0), (c.State, c.DifferenceCents)));
        Assert.Equal((all.Single(a => a.Name == "Old savings").Id, Household.Day(2025, 11, 14), null), (check.OffsetPeriods.Single().AccountId, check.OffsetPeriods.Single().From, check.OffsetPeriods.Single().To));

        Assert.True(await ExtendAsync(through: new Without("/prospera/v1/flow")) == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
        Assert.Contains("\"Old car loan\" was there already", output.ToString());
        Assert.Contains("\"Old renovation loan\" was there already", output.ToString());
    }

    [Fact]
    public async Task Holding_accounts_are_added_and_change_nothing_else()
    {
        Assert.True(await ExtendAsync(through: new Without("/prospera/v1/flow")) == 0, output.ToString());
        Assert.Contains("this Prospera doesn't show money flow yet", output.ToString());
        var (before, worth) = (await TodayAsync(), await WorthAsync());

        Assert.True(await ExtendAsync() == 0, output.ToString());

        Assert.Contains("The holding accounts are added", output.ToString());
        foreach (var (was, now) in before.Zip(await TodayAsync())) Assert.Equal(was, now);
        // They are six months of an earlier year, and nothing outside those is different.
        var after = await WorthAsync();
        Assert.Equal(worth.Select(p => p.Key), after.Select(p => p.Key));
        Assert.Equal([new(2025, 12, 31), new(2026, 1, 31), new(2026, 2, 28), new(2026, 3, 31), new(2026, 4, 30)], worth.Where(p => p.Value != after[p.Key]).Select(p => p.Key).Order());

        var flow = await GetAsync<GetFlowResponse>("/prospera/v1/flow?date.year=2026&date.month=3&date.day=1");
        var van = flow.Accounts.Where(a => a.Name.StartsWith("Van ", StringComparison.Ordinal)).ToDictionary(a => a.Name);
        Assert.Equal((2_100_00 + 200_00, 1_250_00 + 420_00 + 120_00 + 200_00), (van["Van work"].InCents, van["Van work"].OutCents));
        Assert.True(van["Van work"].Step < van["Van loan holding"].Step && van["Van loan holding"].Step < van["Van loan"].Step);
        Assert.Contains(flow.Loops, l => l.AmountCents == 200_00 && l.AccountIds.Contains(van["Van work"].AccountId));
        Assert.Equal(420_00, flow.Movements.Single(m => m.To.Kind == FlowEndKind.OnItsWay && m.To.AccountId == van["Van bills holding"].AccountId).AmountCents);

        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
    }

    /// <summary>Everything the household looks at today, as the server gives it.</summary>
    private async Task<IReadOnlyList<Google.Protobuf.IMessage>> TodayAsync()
    {
        var all = new List<Google.Protobuf.IMessage>
        {
            await GetAsync<ListAccountsResponse>("/prospera/v1/accounts"), await GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth"), await GetAsync<ListGoalProgressResponse>("/prospera/v1/goals:progress"),
            await GetAsync<ListTransferSuggestionsResponse>("/prospera/v1/transfers:suggest"), await GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions"), await GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring"),
            await GetAsync<ListTransactionsResponse>("/prospera/v1/transactions?uncategorised=true"),
            await api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 10 }),
        };
        foreach (var budget in (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets)
        {
            all.AddRange([await GetAsync<Contracts.V1.SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend"), await GetAsync<BudgetPeriod>($"/prospera/v1/budgets/{budget.Id}/period"), await GetAsync<ListEnvelopesResponse>($"/prospera/v1/budgets/{budget.Id}/envelopes")]);
        }

        var scenarios = (await GetAsync<ListScenariosResponse>("/prospera/v1/scenarios")).Scenarios.Select(s => s.Id).ToList();
        Assert.NotEmpty(scenarios);
        foreach (var three in scenarios.Chunk(3)) all.Add(await api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 5, ScenarioIds = { three } }));
        return all;
    }

    private async Task<Dictionary<DateOnly, long>> WorthAsync() =>
        (await GetAsync<GetNetWorthHistoryResponse>("/prospera/v1/net-worth/history?range=HISTORY_RANGE_ALL")).Points.ToDictionary(p => new DateOnly(p.Date.Year, p.Date.Month, p.Date.Day), p => p.HouseholdCents);

    /// <summary>As a server without some part answers.</summary>
    private sealed class Without(string ending) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.AbsolutePath.EndsWith(ending, StringComparison.Ordinal) ? new(System.Net.HttpStatusCode.NotFound) { RequestMessage = request } : await base.SendAsync(request, cancellationToken);
    }

    [Fact]
    public async Task This_week_shows_an_overspent_envelope_a_move_and_a_bill_it_is_short_for()
    {
        Assert.True(await ExtendAsync() == 0, output.ToString());

        var budgets = (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets;
        Assert.All(budgets, b => Assert.Equal(Household.Day(2026, 10, 26), b.StartWeek));
        var joint = budgets.Single(b => b.PersonId.Length == 0);
        var week = await GetAsync<BudgetPeriod>($"/prospera/v1/budgets/{joint.Id}/period");
        Assert.InRange(week.Envelopes.Single(e => e.Name == "Eating out").OverCents, 1_00, 100_00);
        Assert.Equal(-25_00, week.Envelopes.Single(e => e.Name == "Groceries").MovedCents);
        Assert.All(week.Envelopes.Where(e => e.Name != "Eating out"), e => Assert.True(e.LeftCents > 0, $"{e.Name} is at {e.LeftCents}."));

        // By the server's own rule for keeping up.
        var due = (await GetAsync<ListOccurrencesResponse>(
            $"/prospera/v1/recurring/occurrences?from.year=2026&from.month=12&from.day=25&to.year=2027&to.month=12&to.day=24&budget_id={joint.Id}")).Occurrences.Where(o => o.State == OccurrenceState.Due).ToList();
        foreach (var envelope in (await EnvelopesAsync(joint.Id)).Where(e => e.Kind == EnvelopeKind.SetAside))
        {
            var bills = due.Where(o => o.PlannedCents < 0 && (envelope.CategoryIds.Contains(o.CategoryId) || envelope.AccountIds.Contains(o.OtherAccountId)))
                .Select(o => (new DateOnly(o.Due.Year, o.Due.Month, o.Due.Day), -o.PlannedCents)).ToList();
            var shortfall = EnvelopeLedger.Shortfall(week.Envelopes.Single(e => e.EnvelopeId == envelope.Id).LeftCents, _ => envelope.WeeklyCents, LoadedOn, DayOfWeek.Monday, bills);
            if (envelope.Name != "Bills")
            {
                Assert.True(shortfall is null, $"{envelope.Name} is short.");
                continue;
            }

            Assert.Equal(new DateOnly(2027, 1, 17), shortfall!.Value.Due);
            Assert.InRange(shortfall.Value.Cents, 200_00, 240_00);
        }

        await AssertSafeToSpendIsBelievableAsync();

        var suggested = (await GetAsync<ListRecurringSuggestionsResponse>("/prospera/v1/recurring/suggestions")).Suggestions.Select(s => s.MatchText).ToList();
        Assert.Contains("STREAMBOX", suggested);
        Assert.Contains("TUNEFUL PREMIUM", suggested);
    }

    /// <summary>Enough to spend in every budget, and not a year and a half's savings.</summary>
    private async Task AssertSafeToSpendIsBelievableAsync()
    {
        foreach (var budget in (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets)
        {
            var safe = await GetAsync<Contracts.V1.SafeToSpend>($"/prospera/v1/budgets/{budget.Id}/safeToSpend");
            // While a pay or a contribution hasn't arrived it isn't counted, though the late bills are, so a budget may rightly be short.
            Assert.True((safe.SafeCents > 300_00 || safe.Awaited.Count > 0) && safe.SafeCents < 5_000_00, $"{(budget.PersonId.Length == 0 ? "Joint" : "Personal")} has {safe.SafeCents} safe to spend.\n{output}");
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
        var me = (await GetAsync<GetMeResponse>("/prospera/v1/me")).Person;
        await api.CallAsync<Person>(HttpMethod.Post, $"/prospera/v1/people/{me.Id}:rename", new RenamePersonRequest { Id = me.Id, DisplayName = "Lexie", Version = me.Version });

        // Theirs: a bill in their own words, a repayment seen from the loan, and one that has nothing to do with the tool's.
        var broadband = await AddBillAsync(accounts["Joint everyday"], "The internet", "pingle broadband", -95_00, await CategoryAsync("Internet and phone"));
        var piano = await AddBillAsync(accounts["Alex everyday"], "Piano lessons", "PIANO", -80_00, await CategoryAsync("Activities"));
        var loan = await api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Mortgage", Kind = RecurringKind.Transfer, AccountId = accounts["Home loan"].Id, OtherAccountId = accounts["Joint everyday"].Id, AmountCents = 3_300_00,
            Frequency = Frequency.Monthly, FirstDue = Household.Day(2027, 1, 1), MatchText = "REPAYMENT RECEIVED",
        });
        var theirTerms = await api.CallAsync<AccountTerms>(HttpMethod.Put, $"/prospera/v1/accounts/{accounts["Home loan"].Id}/terms", new SetAccountTermsRequest
        {
            AccountId = accounts["Home loan"].Id,
            Loan = new()
            {
                Rates = { new Contracts.V1.RateStep { From = Household.Day(2026, 12, 1), RateBp = 599 } }, RepaymentType = RepaymentType.PrincipalAndInterest, TermEnds = Household.Day(2050, 1, 1),
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Household.Day(2027, 1, 1), SetRepaymentCents = 3_500_00, PaidFromAccountId = accounts["Joint everyday"].Id,
            },
        });
        // A category moved to another group, a shop split, another sorted, a lunch added, the draft confirmed and the suggested transfers linked.
        var medical = (await GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Name == "Medical");
        await api.CallAsync<Category>(HttpMethod.Put, $"/prospera/v1/categories/{medical.Id}", new UpdateCategoryRequest { Id = medical.Id, Version = medical.Version, Name = medical.Name, Group = "Wellbeing", Kind = medical.Kind });
        var shops = (await GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={accounts["Rewards card"].Id}&category_id={await CategoryAsync("Groceries")}")).Transactions;
        await api.CallAsync<Transaction>(HttpMethod.Post, $"/prospera/v1/transactions/{shops[0].Id}:split", new SplitTransactionRequest
        {
            Id = shops[0].Id, Version = shops[0].Version,
            Parts = { new SplitPart { AmountCents = shops[0].AmountCents + 12_00, CategoryId = shops[0].CategoryId }, new SplitPart { AmountCents = -12_00, CategoryId = await CategoryAsync("Eating out") } },
        });
        await api.CallAsync<CategoriseTransactionsResponse>(HttpMethod.Post, "/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { Ids = { shops[1].Id }, CategoryId = await CategoryAsync("Gifts") });
        await api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest
        {
            AccountId = accounts["Rewards card"].Id, Date = Household.Day(2026, 12, 26), AmountCents = -64_50, Description = "Boxing Day lunch", CategoryId = await CategoryAsync("Eating out"),
        });
        var draft = (await GetAsync<ListImportsResponse>("/prospera/v1/imports")).Imports.Single(i => i.State == ImportState.Draft);
        await api.CallAsync<Import>(HttpMethod.Post, $"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Id = draft.Id, Version = draft.Version });
        await api.CallAsync<LinkUnambiguousTransfersResponse>(HttpMethod.Post, "/prospera/v1/transfers:linkUnambiguous", new LinkUnambiguousTransfersRequest());
        var before = await GetAsync<ListTransactionsResponse>("/prospera/v1/transactions");

        Assert.True(await ExtendAsync() == 0, output.ToString());

        // No history was added but the old loans' and the van's, and what was theirs is as it was, down to its version.
        before.TotalCount += OldLoan.Car(new(2025, 6, 1)).Rows.Count + OldLoan.Renovation(new(2025, 6, 1)).Rows.Count + 1 + VanMoney.From(new(2025, 12, 1)).Rows.Count;
        Assert.Equal(before, await GetAsync<ListTransactionsResponse>("/prospera/v1/transactions"));
        var items = (await GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items;
        foreach (var theirs in new[] { broadband, piano, loan }) Assert.Equal(theirs.Version, items.Single(i => i.Id == theirs.Id).Version);
        Assert.Single(items, i => i.MatchText == "PINGLE BROADBAND");
        Assert.Single(items, i => i.AccountId == accounts["Home loan"].Id || i.OtherAccountId == accounts["Home loan"].Id);
        Assert.Contains(items, i => i.Name == "Alex's pay" && i.PersonId == me.Id);
        Assert.Contains("2 already there and left alone: Mortgage, The internet", output.ToString());

        // The envelopes were read back against today's week by the tool; these are what the page should show.
        var joint = (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        var week = await GetAsync<BudgetPeriod>($"/prospera/v1/budgets/{joint.Id}/period");
        Assert.All(week.Envelopes.Where(e => e.Name != "Eating out"), e => Assert.True(e.LeftCents > 0, $"{e.Name} is at {e.LeftCents}."));

        // After weeks with nothing imported, the envelopes hold money for bills nobody recorded as paid, and Joint is rightly short.
        if (day != "2027-01-31") await AssertSafeToSpendIsBelievableAsync();

        // Their rate, their deductions and their pay details are theirs.
        Assert.Equal(theirTerms, await GetAsync<AccountTerms>($"/prospera/v1/accounts/{accounts["Home loan"].Id}/terms"));
        Assert.Contains("Home loan: terms", output.ToString());

        // A second time there is nothing left to do.
        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
        Assert.Contains("Skipped the budget, and changed nothing in it: there are envelopes already. Joint (Groceries, ", output.ToString());
        Assert.Contains("had all of its details already", output.ToString());
    }

    [Fact]
    public async Task Names_every_account_it_cannot_find_and_writes_nothing()
    {
        var accounts = await AccountsAsync();
        var funds = Household.Edit(accounts["Index funds"]);
        funds.Name = "Shares";
        await api.CallAsync<Account>(HttpMethod.Put, $"/prospera/v1/accounts/{funds.Id}", funds);
        // Emptied into the rainy day account, then closed.
        var offset = accounts["Home offset"];
        await api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest
        {
            AccountId = offset.Id, Date = Household.Day(2026, 12, 25), AmountCents = -offset.BalanceCents, Description = "Closing",
        });
        await api.CallAsync<Account>(HttpMethod.Post, $"/prospera/v1/accounts/{offset.Id}:close", new CloseAccountRequest { Version = (await AccountsAsync())["Home offset"].Version });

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

        var fuel = (await GetAsync<ListCategoriesResponse>("/prospera/v1/categories")).Categories.Single(c => c.Name == "Fuel");
        await api.CallAsync<Category>(HttpMethod.Post, $"/prospera/v1/categories/{fuel.Id}:archive", new ArchiveCategoryRequest { Id = fuel.Id, Version = fuel.Version });
        Assert.Contains("\"Fuel\" is archived", await RefusedAsync());
    }

    [Fact]
    public async Task Skips_the_budget_when_an_envelope_exists_even_an_archived_one()
    {
        var joint = (await GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId.Length == 0);
        var mine = await api.CallAsync<Envelope>(HttpMethod.Post, $"/prospera/v1/budgets/{joint.Id}/envelopes", new CreateEnvelopeRequest { BudgetId = joint.Id, Name = "Mine", Kind = EnvelopeKind.Spending, WeeklyCents = 10_00 });
        await api.CallAsync<Envelope>(HttpMethod.Post, $"/prospera/v1/envelopes/{mine.Id}:archive", new ArchiveEnvelopeRequest { Id = mine.Id, Version = mine.Version });

        Assert.True(await ExtendAsync() == 0, output.ToString());

        Assert.Contains("Skipped the budget, and changed nothing in it: there are envelopes already. Joint (Mine, archived).", output.ToString());
        Assert.Empty((await GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items);
        Assert.Contains("Alex's pay: it isn't among the recurring items", output.ToString());
        Assert.True((await GetAsync<AccountTerms>($"/prospera/v1/accounts/{(await AccountsAsync())["Unit loan"].Id}/terms")).Version > 0);
    }

    [Fact]
    public async Task The_forecast_carries_on_from_the_history()
    {
        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Contains("Alex's extra for shared costs: $400.00 a month", output.ToString());
        Assert.Contains("Why the new transfers", output.ToString());

        var accounts = await AccountsAsync();
        var run = await api.CallAsync<RunForecastResponse>(HttpMethod.Post, "/prospera/v1/forecast:run", new RunForecastRequest { Years = 5 });
        Assert.All(run.Gaps, g => Assert.True(g.Kind is ForecastGapKind.RepaidByTerms or ForecastGapKind.SetAsideSpent or ForecastGapKind.SpendingOutsideEnvelopes or ForecastGapKind.EnvelopeFreed or ForecastGapKind.UnsortedSpending or ForecastGapKind.LatePaidFirst
            // The two extras that nobody linked.
            || g is { Kind: ForecastGapKind.TransfersFromHistory, Name: "Rainy day", WeeklyCents: 30_77 }, $"{g.Kind}: {g.Name}: {g.Message}"));
        Assert.DoesNotContain(run.Warnings, w => w.Kind == ForecastWarningKind.Shortfall && (w.AccountId != accounts["Joint everyday"].Id || new DateOnly(w.Date.Year, w.Date.Month, w.Date.Day) < LoadedOn.AddYears(1)));

        // Each loan's next interest is within a twentieth of its last.
        foreach (var name in new[] { "Home loan", "Unit loan", "Car loan" })
        {
            var id = accounts[name].Id;
            var last = (await GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={id}&text=INTEREST%20CHARGED")).Transactions.MaxBy(t => (t.Date.Year, t.Date.Month))!.AmountCents;
            var next = (await GetAsync<ListForecastEventsResponse>($"/prospera/v1/forecast/events?years=1&account_id={id}&kind=FORECAST_EVENT_KIND_INTEREST_CHARGED")).Events[0].AmountCents;
            Assert.InRange(next * 100 / last, 95, 105);

            // And all it was ever charged is right to the cent.
            var check = await GetAsync<CheckLoanInterestResponse>($"/prospera/v1/accounts/{id}/interestCheck");
            Assert.True(check.Charges.Count >= 12);
            Assert.All(check.Charges, c => Assert.Equal((InterestChargeState.Right, 0L, false), (c.State, c.DifferenceCents, c.RateAssumed)));
            Assert.Empty(check.Gaps);
            Assert.Empty(check.Corrections);
        }

        // Refunds like the ones there have been.
        Assert.All(run.TaxYears.Where(y => !y.PartEstimated && y.EndsIn <= 2028), y => Assert.InRange(y.SettledCents, -3_500_00, -500_00));
        await AssertSafeToSpendIsBelievableAsync();
    }

    [Fact]
    public async Task Five_years_on_the_envelopes_that_pay_loans_have_spent_only_what_they_leave()
    {
        // The figures are from "JJ" of docs/prospera/superpowers/plans/2026-12-26-forecast-figures.py.
        await GoToAsync(new(2026, 12, 26));
        // Those have Index funds at its last recorded value, not at what it holds.
        Assert.True(await ExtendAsync(through: new Without("/prospera/v1/securities")) == 0, output.ToString());
        Assert.Contains("Skipped the shares", output.ToString());

        await using var scope = later!.Services.CreateAsyncScope();
        var ran = await scope.ServiceProvider.GetRequiredService<ForecastRunner>().RunAsync(5, Array.Empty<Guid>(), TestContext.Current.CancellationToken);

        long Spent(string label) => -ran.Result.Events.Where(e => e.Kind == EventKind.Spending && e.Label == label).Sum(e => e.AmountCents);
        Assert.Equal((126_91L, 67_45L, 734_66L), (Spent("Home loan"), Spent("Car loan"), Spent("Unit")));
        // That figure has what the transfer to Index funds leaves of its envelope as spent; it goes to Index funds too, and grows there.
        // It is also without what the first day makes up for, a car loan's interest on what was owed until 15 December's repayment, and
        // the tax on what was earned from July to the start. Nor does it have the two extras to Rainy day, which go on at their average and earn interest.
        var plan = ran.Result.Plan;
        Assert.Equal([("Health insurance", 368_00L), ("Index funds", 500_00L), ("Index funds", 500_00L), ("Transfer with Alex everyday", 500_00L), ("Transfer with Alex everyday", 500_00L)],
            plan.Flows.Where(f => f.CaughtUp).Select(f => (f.Name, f.AmountCents)).Order());
        var spentInstead = Forecaster.Run(plan with
        {
            Spending = [.. plan.Spending.Select(l => l with { ToAccount = null })],
            Flows = [.. plan.Flows.Where(f => !f.CaughtUp && f.Name != "Transfers to Rainy day")],
            Accounts = [.. plan.Accounts.Select(a => a with { Known = null })],
            RunBack = plan.RunBack! with { Earned = null },
        });
        Assert.Equal(1_860_958_57, spentInstead.Plan.Accounts.Sum(a => a.OpeningCents) + spentInstead.Events.Sum(e => e.AmountCents));
        var invested = -ran.Result.Events.Where(e => e.Kind == EventKind.TransferOut && e.Label == "Investing").Sum(e => e.AmountCents);
        Assert.Equal(-spentInstead.Events.Where(e => e.Kind == EventKind.Spending && e.Label == "Investing").Sum(e => e.AmountCents), invested);
        var freed = Assert.Single(ForecastRunner.ToMessage(ran).Gaps, g => g.Kind == ForecastGapKind.EnvelopeFreed);
        Assert.Equal(("Car loan", 139_00L), (freed.Name, freed.WeeklyCents));
        Assert.StartsWith("$139.00 a week is freed once Car loan is cleared in May 2029", freed.Message);
    }

    [Fact]
    public async Task Each_what_if_changes_the_forecast_and_one_with_its_name_is_left_alone()
    {
        var mine = await api.CallAsync<Scenario>(HttpMethod.Post, "/prospera/v1/scenarios", new CreateScenarioRequest { Name = "rates up 1%", Note = "Mine" });

        Assert.True(await ExtendAsync() == 0, output.ToString());

        var scenarios = (await GetAsync<ListScenariosResponse>("/prospera/v1/scenarios")).Scenarios;
        Assert.Equal(4, scenarios.Count);
        Assert.Equal(mine, scenarios.Single(s => s.Id == mine.Id));
        var others = scenarios.Where(s => s.Id != mine.Id).ToList();
        var compared = await api.CallAsync<CompareScenariosResponse>(HttpMethod.Post, "/prospera/v1/scenarios:compare",
            new CompareScenariosRequest { Years = 5, Combinations = { others.Select(s => new Combination { ScenarioIds = { s.Id } }) } });
        var results = others.Zip(compared.Combinations).ToDictionary(r => r.First.Name, r => r.Second);
        Assert.All(results.Values, r => Assert.DoesNotContain(r.Forecast.Warnings, w => w.Kind == ForecastWarningKind.ChangeLeftOut));
        var interest = compared.Baseline.Summary.InterestChargedCents;
        var less = results["Spend less, pay off the home loan"].Summary;
        Assert.True(less.NetWorthDifferenceCents > 0 && less.InterestChargedCents < interest);
        Assert.True(results["Sam takes six months off"].Summary.NetWorthDifferenceCents < -20_000_00);
        Assert.True(results["A newer car for Sam"].Summary.InterestChargedCents > interest);
        // None of them overdraws anyone in its first year who wouldn't be anyway.
        Assert.All(results.Values, r => Assert.DoesNotContain(r.Forecast.Warnings, w => w.Kind == ForecastWarningKind.Shortfall && new DateOnly(w.Date.Year, w.Date.Month, w.Date.Day) < LoadedOn.AddYears(1)));

        Assert.True(await ExtendAsync() == 0, output.ToString());
        Assert.Equal(0, sent.Writes);
    }

    [Fact]
    public async Task Refuses_when_a_loan_was_not_charged_its_rate_and_writes_nothing()
    {
        var loan = (await AccountsAsync())["Unit loan"];
        await api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = loan.Id, Date = Household.Day(2026, 12, 2), AmountCents = -900_00, Description = "Interest charged" });

        var message = await RefusedAsync();

        Assert.Contains("\"Unit loan\" was charged $900.00 interest on 2026-12-02", message);
        Assert.Equal(0, sent.Budgets);
    }

    [Fact]
    public async Task Stopping_before_the_envelopes_can_be_run_again()
    {
        Assert.Equal(1, await ExtendAsync(through: new FailsAfter(writes: 12)));
        Assert.Contains("stopped half-way, while adding recurring items", output.ToString());

        Assert.True(await ExtendAsync() == 0, output.ToString());

        var items = (await GetAsync<ListRecurringItemsResponse>("/prospera/v1/recurring")).Items;
        Assert.Equal(BudgetDesign.Recurring("Alex", "Sam").Count + ForecastDesign.Extras("Alex", "Sam").Count, items.Count);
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
            // Running and comparing forecasts stores nothing.
            if (request.Method != HttpMethod.Get && !request.RequestUri!.AbsolutePath.EndsWith(":run", StringComparison.Ordinal) && !request.RequestUri.AbsolutePath.EndsWith(":compare", StringComparison.Ordinal)) Writes++;
            if (request.RequestUri!.AbsolutePath.StartsWith("/prospera/v1/budgets", StringComparison.Ordinal)) Budgets++;
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class WithoutBudgets : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.AbsolutePath.StartsWith("/prospera/v1/recurring", StringComparison.Ordinal) ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)) : base.SendAsync(request, cancellationToken);
    }

    private sealed class FailsAfter(int writes) : DelegatingHandler
    {
        private int left = writes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.Method != HttpMethod.Get && left-- <= 0 ? throw new HttpRequestException("The network is down.") : base.SendAsync(request, cancellationToken);
    }
}
