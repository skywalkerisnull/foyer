using Google.Protobuf;
using Prospera.Contracts.V1;
using Date = Google.Type.Date;
using Microsoft.Playwright;
using Prospera.IntegrationTests;

namespace Prospera.EndToEndTests;

/// <summary>
/// An invented household on a server of its own, on Friday 25 December 2026: one person with an everyday account, a home loan, and
/// three months of pays, groceries and power bills. Nothing is set up from them yet. It is made through the API, because
/// other journeys enter accounts and transactions by hand.
/// </summary>
public sealed class Scene : IAsyncDisposable
{
    public static readonly DateOnly Today = new(2026, 12, 25);
    private const string Username = "alex";

    public required E2eHost Host { get; init; }
    public required HttpClient Api { get; init; }
    public required Person Alex { get; init; }
    public Account Everyday { get; private set; } = null!;
    public Account Loan { get; private set; } = null!;
    private Dictionary<string, string> categories = [];

    public static async Task<Scene> StartAsync(E2eFixture fixture, IReadOnlyList<Prospera.Server.Feeds.IBankFeedProvider>? feeds = null)
    {
        var host = await fixture.OwnHostAsync(Today, feeds);
        var api = await host.ApiAsync(Username);
        var scene = new Scene { Host = host, Api = api, Alex = await api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { NewDisplayName = "Alex" }) };
        scene.categories = (await api.CallAsync<ListCategoriesResponse>(HttpMethod.Get, "/prospera/v1/categories")).Categories.ToDictionary(c => c.Name, c => c.Id);
        scene.Everyday = await scene.AddAccountAsync("Everyday", AccountKind.Transaction, 400_000);
        scene.Loan = await scene.AddAccountAsync("Home loan", AccountKind.Mortgage, -30_000_000);
        await Task.WhenAll(scene.History());
        // The rule sorts what is imported later.
        await api.CallAsync<CategoryRule>(HttpMethod.Post, "/prospera/v1/rules", new CreateRuleRequest { Text = "Corner Grocer", CategoryId = scene.Category("Groceries") });
        return scene;
    }

    public async ValueTask DisposeAsync()
    {
        Api.Dispose();
        await Host.DisposeAsync();
    }

    /// <summary>The address of a set aside envelope with goals, once everything is set up.</summary>
    public string SetAside { get; private set; } = "";

    /// <summary>A shares account with holdings, once everything is set up, and the address of one of them.</summary>
    public Account Shares { get; private set; } = null!;
    public string Holding { get; private set; } = "";
    /// <summary>The panels that only some accounts and holdings have, once everything is set up.</summary>
    public IReadOnlyList<string> AccountPanels { get; private set; } = [];

    /// <summary>The address of an offset account with days, once everything is set up.</summary>
    public string Offset { get; private set; } = "";

    public string Category(string name) => categories[name];

    public Task<IPage> SignInAsync(bool javaScript = true, bool phone = false, ColorScheme? colorScheme = null, bool touch = false) =>
        phone ? Host.SignInAsync(Username, javaScript, 390, 844, colorScheme, touch: touch) : Host.SignInAsync(Username, javaScript, colorScheme: colorScheme, touch: touch);

    public static Date Day(DateOnly day) => new() { Year = day.Year, Month = day.Month, Day = day.Day };

    public Task<Account> AddAccountAsync(string name, AccountKind kind, long opening, string lastFour = "") =>
        Api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = name, Kind = kind, LastFour = lastFour, OpeningDate = new() { Year = 2026, Month = 1, Day = 1 }, OpeningBalanceCents = opening,
            Source = kind is AccountKind.Property or AccountKind.Super ? BalanceSource.Values : kind is AccountKind.Shares ? BalanceSource.Holdings : BalanceSource.Transactions, Owners = { new AccountOwner { PersonId = Alex.Id, BasisPoints = 10000 } },
        });

    public Task<Transaction> SpendAsync(DateOnly day, long cents, string description, string category) =>
        Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest
        {
            AccountId = Everyday.Id, Date = Day(day), AmountCents = cents, Description = description, CategoryId = category.Length == 0 ? "" : Category(category),
        });

    /// <summary>A joint account to pay cards from.</summary>
    public Account? Joint { get; private set; }

    /// <summary>Sam, with a card of Sam's own, on which $212.47 is only the first three purchases, and $60.50 is either of two pairs.</summary>
    /// <param name="daysLater">How long after the first nine days of December.</param>
    public async Task<(Account Card, IReadOnlyList<Transaction> Bought)> SamsCardAsync(int daysLater = 0)
    {
        var sam = await Api.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/people", new CreatePersonRequest { DisplayName = "Sam" });
        Joint = await AddAsync("Bills and food", AccountKind.Transaction, 900_000, new() { PersonId = Alex.Id, BasisPoints = 5000 }, new() { PersonId = sam.Id, BasisPoints = 5000 });
        var card = await AddAsync("Sam's card", AccountKind.CreditCard, 0, new AccountOwner { PersonId = sam.Id, BasisPoints = 10000 });
        var bought = new List<Transaction>();
        foreach (var (day, cents, what) in new[] { (1, 8_620, "Hardware Barn"), (3, 6_490, "Chemist"), (4, 6_137, "Fuel stop"), (5, 1_850, "Lunch bar"), (7, 4_200, "Bookshop"), (8, 4_195, "Garden centre"), (9, 1_855, "Bakery") })
        {
            bought.Add(await Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = card.Id, Date = Day(new(2026, 12, day + daysLater)), AmountCents = -cents, Description = what }));
        }

        return (card, bought);

        Task<Account> AddAsync(string name, AccountKind kind, long opening, params AccountOwner[] owners) => Api.CallAsync<Account>(HttpMethod.Post, "/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = name, Kind = kind, OpeningDate = new() { Year = 2026, Month = 1, Day = 1 }, OpeningBalanceCents = opening, Source = BalanceSource.Transactions, Owners = { owners },
        });
    }

    /// <summary>Pays a card from the joint account. Returns what arrives.</summary>
    public async Task<Transaction> PayCardAsync(Account card, DateOnly day, long cents)
    {
        await TransferAsync(Joint!, card, day, cents);
        return (await Api.CallAsync<ListTransactionsResponse>(HttpMethod.Get, $"/prospera/v1/transactions?account_id={card.Id}")).Transactions.Single(t => t.AmountCents == cents);
    }

    /// <summary>Turns shared spending on from 23 November, with nothing usually for anyone else.</summary>
    public async Task ShareAsync()
    {
        var from = Day(new(2026, 11, 23));
        foreach (var budget in (await Api.CallAsync<ListBudgetsResponse>(HttpMethod.Get, "/prospera/v1/budgets")).Budgets)
        {
            await Api.CallAsync<Budget>(HttpMethod.Put, $"/prospera/v1/budgets/{budget.Id}", new UpdateBudgetRequest { Version = budget.Version, StartWeek = from });
        }

        var sharing = await Api.CallAsync<SharedSpending>(HttpMethod.Get, "/prospera/v1/sharing");
        await Api.CallAsync<SharedSpending>(HttpMethod.Put, "/prospera/v1/sharing", new SetSharingRequest { Version = sharing.Version, Choice = new() { On = true, From = from } });
    }

    /// <summary>A linked transfer, on one day.</summary>
    public async Task TransferAsync(Account from, Account to, DateOnly day, long cents)
    {
        var sides = new List<Transaction>();
        foreach (var (account, moved) in new[] { (from, -cents), (to, cents) })
            sides.Add(await Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = account.Id, Date = Day(day), AmountCents = moved, Description = "Transfer" }));
        await Api.CallAsync<LinkTransferResponse>(HttpMethod.Post, "/prospera/v1/transfers", new LinkTransferRequest { OutId = sides[0].Id, InId = sides[1].Id });
    }

    /// <summary>The pay as a recurring item, without what it is before tax.</summary>
    public Task<RecurringItem> AddPayAsync() =>
        Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Employer Pay", Kind = RecurringKind.Income, AccountId = Everyday.Id, PersonId = Alex.Id, CategoryId = Category("Salary"), AmountCents = 300_000,
            Frequency = Frequency.Fortnightly, FirstDue = Day(new(2027, 1, 1)), MatchText = "EMPLOYER PAY",
        });

    /// <summary>The home loan's rate and term, repaid each month from the everyday account.</summary>
    /// <param name="loan">What each repayment covers.</param>
    public Task<AccountTerms> EnterLoanAsync(LoanTerms loan)
    {
        loan.Rates.Add(new RateStep { From = new() { Year = 2026, Month = 1, Day = 1 }, RateBp = 584 });
        loan.TermEnds = Day(new(2050, 6, 30));
        loan.RepaymentFrequency = Frequency.Monthly;
        loan.FirstRepayment = Day(new(2027, 1, 1));
        loan.PaidFromAccountId = Everyday.Id;
        return Api.CallAsync<AccountTerms>(HttpMethod.Put, $"/prospera/v1/accounts/{Loan.Id}/terms", new SetAccountTermsRequest { Loan = loan });
    }

    /// <summary>
    /// A file for the home loan with its bank's notes, of a rate from 1 September and two offset accounts: Holidays, with $40,000, from
    /// 1 October, and Pay account, an everyday account with $20,000, from 1 November. The loan has terms by then, so its page offers them.
    /// </summary>
    /// <returns>The two accounts, and the import.</returns>
    public async Task<(Account Holidays, Account Pay, Import Import)> BankNotesAsync()
    {
        const string rows = """
            Date,Amount,Description
            2026-08-25,0.00,PLEASE NOTE FROM 01 Sep 2026 YOUR DEBIT INT RATE IS 5.11%
            2026-10-01,0.00,ACCOUNT #99-000-7301 ADDED AS OFFSET ACCOUNT
            2026-11-01,0.00,ACCOUNT #99-000-7302 ADDED AS OFFSET ACCOUNT

            """;
        var (holidays, pay) = (await AddAccountAsync("Holidays", AccountKind.Savings, 4_000_000, "7301"), await AddAccountAsync("Pay account", AccountKind.Transaction, 2_000_000, "7302"));
        var draft = await Api.CallAsync<Import>(HttpMethod.Post, "/prospera/v1/imports", new StartImportRequest { AccountId = Loan.Id, FileName = "loan.csv", Content = ByteString.CopyFromUtf8(rows) });
        var import = await Api.CallAsync<Import>(HttpMethod.Post, $"/prospera/v1/imports/{draft.Id}:confirm", new ConfirmImportRequest { Version = draft.Version });
        Assert.Equal(NotedTermsState.Offered, (await Api.CallAsync<NotedTerms>(HttpMethod.Get, $"/prospera/v1/accounts/{Loan.Id}/notedTerms")).State);
        return (holidays, pay, import);
    }

    /// <summary>Everything else set up too: every page then has all it can show.</summary>
    /// <returns>The addresses of an envelope's page and a what-if's.</returns>
    public async Task<(string Envelope, string Scenario)> SetUpAsync()
    {
        var pay = await AddPayAsync();
        var (super, unit) = (await AddAccountAsync("Super", AccountKind.Super, 0), await AddAccountAsync("Unit", AccountKind.Property, 0));
        foreach (var (account, cents) in new[] { (super, 9_000_000), (unit, 50_000_000) })
            await Api.CallAsync<RecordedValue>(HttpMethod.Put, $"/prospera/v1/accounts/{account.Id}/values", new RecordValueRequest { Date = new() { Year = 2026, Month = 6, Day = 30 }, AmountCents = cents });
        await AddAccountAsync("Card", AccountKind.CreditCard, -50_000);
        await AddItemAsync("Power Company", "Electricity and gas", -12_000);
        var rent = await AddItemAsync("Rent for the unit", "Other income", 200_000);
        await Api.CallAsync<PayDetail>(HttpMethod.Put, $"/prospera/v1/recurring/{pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 10_400_000, SuperAccountId = super.Id });
        await Api.CallAsync<RentalDetail>(HttpMethod.Put, $"/prospera/v1/accounts/{unit.Id}/rental", new SetRentalDetailRequest { ItemIds = { rent.Id } });
        // With nothing in it, so the loan's interest is what it was.
        var offset = await AddAccountAsync("Rainy day", AccountKind.Offset, 0);
        Offset = $"/prospera/accounts/{offset.Id}";
        await EnterLoanAsync(new()
        {
            RepaymentType = RepaymentType.InterestOnly, InterestOnlyUntil = Day(new(2028, 7, 1)),
            OffsetPeriods = new() { Periods = { new OffsetPeriod { AccountId = offset.Id, To = Day(new(2026, 3, 31)) }, new OffsetPeriod { AccountId = offset.Id, From = Day(new(2026, 12, 1)) } } },
        });
        // Interest for its check: $1,488.00 for 31 days and $1,344.00 for 28 are right, April's is $50 out and May's isn't there.
        foreach (var (month, cents) in new[] { (2, 148_800), (3, 134_400), (4, 153_800), (6, 148_800) })
        {
            foreach (var (moved, text) in new[] { (-cents, "Interest charged"), (cents, "Repayment") })
                await Api.CallAsync<Transaction>(HttpMethod.Post, "/prospera/v1/transactions", new CreateTransactionRequest { AccountId = Loan.Id, Date = Day(new(2026, month, 1)), AmountCents = moved, Description = text });
        }

        // One with no category, and a week that is over.
        await SpendAsync(Today, -4_550, "Bus Fares", "");
        await SpendAsync(Today, -40_000, "Corner Grocer", "Groceries");
        var budget = (await Api.CallAsync<ListBudgetsResponse>(HttpMethod.Get, "/prospera/v1/budgets")).Budgets.Single(b => b.PersonId == Alex.Id);
        await Api.CallAsync<Budget>(HttpMethod.Put, $"/prospera/v1/budgets/{budget.Id}", new UpdateBudgetRequest { Version = budget.Version, StartWeek = Day(new(2026, 12, 14)) });
        var groceries = await AddEnvelopeAsync("Groceries", EnvelopeKind.Spending, "Groceries", 15_000);
        var bills = await AddEnvelopeAsync("Bills", EnvelopeKind.SetAside, "Electricity and gas", 3_000);
        var scenario = await Api.CallAsync<Scenario>(HttpMethod.Post, "/prospera/v1/scenarios", new CreateScenarioRequest { Name = "Rates rise 0.5" });
        await Api.CallAsync<Scenario>(HttpMethod.Post, $"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = new() { ShiftRates = new() { Scope = RateScope.Both, From = Day(new(2027, 2, 1)), DeltaBp = 50 } } });
        // One that is behind and one that waits for it, and a debt.
        foreach (var (name, account, cents) in new[] { ("Emergency fund", Everyday, 90_000_000L), ("Trip", Everyday, 500_000L), ("Clear the loan", Loan, 0L) })
            await Api.CallAsync<Goal>(HttpMethod.Post, "/prospera/v1/goals", new CreateGoalRequest { Name = name, AccountId = account.Id, TargetCents = cents, TargetDate = Day(new(2028, 6, 30)) });
        // Two on one envelope, which its bill empties faster than it fills.
        foreach (var (name, cents) in new[] { ("Winter power bills", 60_000L), ("A new heater", 120_000L) })
            await Api.CallAsync<Goal>(HttpMethod.Post, "/prospera/v1/goals", new CreateGoalRequest { Name = name, EnvelopeId = bills.Id, TargetCents = cents, TargetDate = Day(new(2027, 6, 30)) });
        var entry = await AddSharesAsync();
        // An assistant that was refused, then allowed.
        await Host.AskAsAssistantAsync(Username, "list_accounts");
        await Api.CallAsync<AssistantAccess>(HttpMethod.Post, "/prospera/v1/assistant:allow", new AllowAssistantRequest());
        await Host.AskAsAssistantAsync(Username, "get_spending", """{"from":"2026-10","to":"2026-11"}""");
        SetAside = $"/prospera/week/envelopes/{bills.Id}";
        await ReconcileLoanAsync();
        var closed = await AddAccountAsync("Old savings", AccountKind.Savings, 0);
        await Api.CallAsync<Account>(HttpMethod.Post, $"/prospera/v1/accounts/{closed.Id}:close", new CloseAccountRequest { Version = closed.Version, ClosedOn = Day(Today) });
        AccountPanels = [$"/prospera/accounts/{closed.Id}", $"/prospera/accounts/{closed.Id}/reopen", $"/prospera/accounts/{unit.Id}", $"/prospera/accounts/{unit.Id}/rental", $"/prospera/accounts/{unit.Id}/rental/remove", $"/prospera/accounts/{unit.Id}/value", $"/prospera/accounts/{unit.Id}/values",
            $"/prospera/accounts/{unit.Id}/values/2026-06-30/delete", $"{Offset}/offset/add?became=offset", $"{Offset}/offset/{Loan.Id}/0/change", $"{Offset}/offset/{Loan.Id}/0/remove", $"/prospera/accounts/{Everyday.Id}/reconcile", $"/prospera/accounts/{Everyday.Id}/cover",
            $"/prospera/accounts/{Everyday.Id}/edit", $"{Holding}/entries/{entry}/edit", $"{Holding}/entries/{entry}/delete"];
        return ($"/prospera/week/envelopes/{groceries.Id}", $"/prospera/whatif/{scenario.Id}");

        Task<RecurringItem> AddItemAsync(string name, string category, long cents) =>
            Api.CallAsync<RecurringItem>(HttpMethod.Post, "/prospera/v1/recurring", new CreateRecurringItemRequest
            {
                Name = name, Kind = cents < 0 ? RecurringKind.Bill : RecurringKind.Income, AccountId = Everyday.Id, CategoryId = Category(category), AmountCents = cents,
                Frequency = Frequency.Monthly, FirstDue = Day(new(2026, 12, 10)), MatchText = name,
            });
        Task<Envelope> AddEnvelopeAsync(string name, EnvelopeKind kind, string category, long weekly) =>
            Api.CallAsync<Envelope>(HttpMethod.Post, $"/prospera/v1/budgets/{budget.Id}/envelopes", new CreateEnvelopeRequest
            {
                BudgetId = budget.Id, Name = name, Kind = kind, WeeklyCents = weekly, StartWeek = Day(new(2026, 12, 14)), CategoryIds = { Category(category) },
            });
    }

    /// <summary>The loan reconciled to the end of March, and the statement to the end of June half done and $50 out.</summary>
    private async Task ReconcileLoanAsync()
    {
        var open = await StartAsync(new(2026, 3, 31), -30_000_000);
        await TickAsync(new() { All = true });
        await Api.CallAsync<FinishReconciliationResponse>(HttpMethod.Post, $"/prospera/v1/reconciliations/{open.Id}:finish", new FinishReconciliationRequest { Version = (await ReadAsync()).Open.Version });
        open = await StartAsync(new(2026, 6, 30), -30_005_000);
        await TickAsync(new() { TransactionIds = { (await ReadAsync()).Lines.Take(3).Select(l => l.TransactionId) } });

        Task<Reconciliation> StartAsync(DateOnly date, long cents) => Api.CallAsync<Reconciliation>(HttpMethod.Post, $"/prospera/v1/accounts/{Loan.Id}/reconciliation",
            new StartReconciliationRequest { StatementDate = Day(date), ClosingCents = cents });
        Task<AccountReconciliation> ReadAsync() => Api.CallAsync<AccountReconciliation>(HttpMethod.Get, $"/prospera/v1/accounts/{Loan.Id}/reconciliation");
        Task TickAsync(TickTransactionsRequest request)
        {
            (request.Id, request.Ticked) = (open.Id, true);
            return Api.CallAsync<TickTransactionsResponse>(HttpMethod.Post, $"/prospera/v1/reconciliations/{open.Id}:tick", request);
        }
    }

    /// <summary>Two holdings, one with an old price and a cost that isn't known, and one all sold.</summary>
    /// <returns>The id of the first entry.</returns>
    private async Task<string> AddSharesAsync()
    {
        Shares = await AddAccountAsync("Index funds", AccountKind.Shares, 0);
        var first = await EnterAsync("TSAU1", "Tallow Street Australian Index", HoldingEntryKind.AlreadyOwn, new(2026, 1, 15), 120_50000000, 11_000_00, 95_120_000);
        await EnterAsync("TSAU1", "", HoldingEntryKind.Buy, new(2026, 12, 23), 10_00000000, 995_50);
        await EnterAsync("KSTR1", "Kestrel Infrastructure", HoldingEntryKind.AlreadyOwn, new(2026, 3, 2), 2_000_00000000, 0, 3_450_000);
        await EnterAsync("TSWD1", "Tallow Street World Index", HoldingEntryKind.Buy, new(2026, 2, 2), 40_00000000, 2_000_00);
        await EnterAsync("TSWD1", "", HoldingEntryKind.Sell, new(2026, 8, 3), 40_00000000, 2_310_00);
        await Api.CallAsync<SecurityPrice>(HttpMethod.Put, $"/prospera/v1/securities/{first.SecurityId}/prices", new RecordPriceRequest { Date = Day(new(2026, 12, 24)), PriceMicros = 101_250_000 });
        Holding = $"/prospera/shares/{Shares.Id}/{first.SecurityId}";
        return first.Id;

        Task<HoldingEntry> EnterAsync(string code, string name, HoldingEntryKind kind, DateOnly on, long units, long cents, long? price = null)
        {
            var request = new CreateEntryRequest
            {
                AccountId = Shares.Id, NewSecurity = new() { Code = code, Name = name.Length > 0 ? name : code, Exchange = SecurityExchange.NotListed, Kind = SecurityKind.Fund }, Kind = kind, Date = Day(on), UnitsE8 = units, AmountCents = cents,
            };
            if (price is { } micros) request.PriceMicros = micros;
            return Api.CallAsync<HoldingEntry>(HttpMethod.Post, "/prospera/v1/holdings/entries", request);
        }
    }

    private IEnumerable<Task> History()
    {
        for (var pay = new DateOnly(2026, 9, 18); pay < Today; pay = pay.AddDays(14)) yield return SpendAsync(pay, 300_000, "Employer Pay", "Salary");
        for (var shop = new DateOnly(2026, 9, 16); shop < Today; shop = shop.AddDays(7)) yield return SpendAsync(shop, -15_000, "Corner Grocer", "Groceries");
        for (var bill = new DateOnly(2026, 9, 10); bill < Today; bill = bill.AddMonths(1)) yield return SpendAsync(bill, -12_000, "Power Company", "Electricity and gas");
    }

    /// <summary>The address of a goal, by its name.</summary>
    public async Task<string> GoalAsync(string name) => $"/prospera/goals/{(await Api.CallAsync<ListGoalsResponse>(HttpMethod.Get, "/prospera/v1/goals")).Goals.Single(g => g.Name == name).Id}";

    /// <summary>The address that a what-if's first change is under.</summary>
    public async Task<string> ChangeAsync(string scenario) => $"{scenario}/changes/{(await Api.CallAsync<Scenario>(HttpMethod.Get, "/prospera/v1/scenarios" + scenario["/prospera/whatif".Length..])).Changes[0].Id}";
}
