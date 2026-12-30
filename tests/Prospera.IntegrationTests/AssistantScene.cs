using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

/// <summary>
/// A household of two who both sign in, on a database of its own, on Friday 25 December 2026. What an assistant must never be told
/// is planted in it with texts and amounts that are nowhere else (<see cref="Planted"/>).
/// </summary>
internal sealed class AssistantScene : IAsyncDisposable
{
    public static readonly DateOnly Today = new(2026, 12, 25);

    /// <summary>In descriptions, notes, match_text, the last four digits, the institution, pay before tax and what goes to super before tax.</summary>
    public static readonly IReadOnlyList<string> Planted = ["ZQDESCRIPTION", "ZQNOTE", "ZQMATCH", "7391", "ZQBANK", "13579100", "135,791", "43700", "437.00"];

    public required ProsperaFactory Host { get; init; }
    public required Household Home { get; init; }
    public required string AlexSubject { get; init; }
    public required string SamSubject { get; init; }
    public required HttpClient Sam { get; init; }
    public Account Everyday { get; private set; } = null!;
    public Account Loan { get; private set; } = null!;
    public RecurringItem Pay { get; private set; } = null!;
    public RecurringItem Power { get; private set; } = null!;
    public Envelope Groceries { get; private set; } = null!;
    public Scenario Rates { get; private set; } = null!;
    public Scenario Raise { get; private set; } = null!;
    /// <summary>An investment property.</summary>
    public Scenario Unit { get; private set; } = null!;
    public Account Super { get; private set; } = null!;
    public Account Flat { get; private set; } = null!;
    public RecurringItem Rent { get; private set; } = null!;

    /// <summary>Two people, no figures.</summary>
    public static async Task<AssistantScene> EmptyAsync(ProsperaFixture fixture)
    {
        var host = fixture.OnNewDatabase(Today, assistants: true);
        var (alex, sam) = (ProsperaFixture.NewSubject(), ProsperaFixture.NewSubject("sam"));
        var home = await Household.CreateAsync(fixture, host, alex);
        var samClient = await fixture.ApiClientAsync(host, ProsperaRoles.Member, sam);
        await samClient.CallAsync<Person>(HttpMethod.Post, "/prospera/v1/me:link", new LinkMeRequest { PersonId = home.Sam.Id });
        return new() { Host = host, Home = home, AlexSubject = alex, SamSubject = sam, Sam = samClient };
    }

    public static async Task<AssistantScene> CreateAsync(ProsperaFixture fixture)
    {
        var scene = await EmptyAsync(fixture);
        await scene.FillAsync();
        return scene;
    }

    public async ValueTask DisposeAsync()
    {
        Sam.Dispose();
        Home.Dispose();
        await Host.DisposeAsync();
    }

    public Task<AssistantAccess> AllowAsync(HttpClient who) => who.CallAsync<AssistantAccess>(HttpMethod.Post, "/prospera/v1/assistant:allow", new AllowAssistantRequest());

    public Task<AssistantAccess> StopAsync(HttpClient who) => who.CallAsync<AssistantAccess>(HttpMethod.Post, "/prospera/v1/assistant:stop", new StopAssistantRequest());

    public async Task BothAllowAsync()
    {
        await AllowAsync(Home.Client);
        await AllowAsync(Sam);
    }

    /// <summary>A plain client that calls the API as an assistant's tool would, with the front's word for every method.</summary>
    public async Task<HttpClient> AssistantAsync(ProsperaFixture fixture)
    {
        var token = await fixture.AssistantTokenAsync(AlexSubject);
        var client = Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add(Foyer.AssistantCall.Header, AssistantDoor.Proof(Host.Services, token));
        return client;
    }

    /// <summary>A real MCP client at Foyer's own server, connected as this person's assistant, whom they have let look and change in Prospera.</summary>
    public async Task<McpClient> ConnectAsync(ProsperaFixture fixture, string? subject = null)
    {
        var client = Host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await fixture.AssistantTokenAsync(subject ?? AlexSubject));
        using (var person = await fixture.ApiClientAsync(Host, ProsperaRoles.Member, subject ?? AlexSubject)) await AssistantDoor.LetInAsync(client, person);
        return await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, client, ownsHttpClient: true),
            cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>Every tool that only looks, with arguments it answers to.</summary>
    public IReadOnlyList<(string Tool, Dictionary<string, object?> Arguments)> Calls =>
    [
        ("get_overview", []),
        ("get_budget", []),
        ("get_budget", new() { ["month"] = "2026-11" }),
        ("list_bills", new() { ["from"] = "2026-12-01", ["to"] = "2027-02-28" }),
        ("list_goals", []),
        ("list_accounts", []),
        ("list_categories", []),
        ("get_net_worth", []),
        ("get_spending", new() { ["from"] = "2026-10", ["to"] = "2026-11" }),
        ("get_forecast", new() { ["years"] = 5 }),
        ("list_what_ifs", []),
        ("compare_what_ifs", new() { ["ids"] = new[] { Rates.Id }, ["years"] = 5 }),
        ("try_what_if", new() { ["years"] = 5, ["changes"] = new object[] { new { kind = "set_repayment", account_id = Loan.Id, from = "2027-02-01", amount_cents = 260_000 } } }),
    ];

    /// <summary>The tools that change something.</summary>
    public static readonly IReadOnlyList<string> Changers = ["add_category", "add_rule", "change_category"];

    /// <summary>One change of every kind that can be tried, by its kind.</summary>
    public IReadOnlyDictionary<string, object> Changes
    {
        get
        {
            var (everyday, loan, owners) = (Everyday.Id, Loan.Id, new[] { new { person_id = Home.Alex.Id, share_bp = 10_000 } });
            const string From = "2027-02-01";
            return new Dictionary<string, object>
            {
                ["one_off"] = new { kind = "one_off", name = "Trip", from = From, amount_cents = 50_000, from_account_id = everyday },
                ["new_bill"] = new { kind = "new_bill", name = "Gym", from = From, amount_cents = 5_000, how_often = "monthly", account_id = everyday },
                ["new_income"] = new { kind = "new_income", name = "Lodger", from = From, amount_cents = 5_000, how_often = "weekly", account_id = everyday },
                ["new_transfer"] = new { kind = "new_transfer", name = "Extra", from = From, amount_cents = 5_000, how_often = "four_weekly", account_id = everyday, to_account_id = loan },
                ["change_bill_or_income"] = new { kind = "change_bill_or_income", item_id = Power.Id, from = From, percent_bp = 11_000 },
                ["stop_bill_or_income"] = new { kind = "stop_bill_or_income", item_id = Power.Id, from = From },
                ["change_spending"] = new { kind = "change_spending", envelope_id = Groceries.Id, from = From, amount_cents = 15_000 },
                ["set_rate"] = new { kind = "set_rate", account_id = loan, from = From, rate_bp = 550 },
                ["move_rates"] = new { kind = "move_rates", whose_rates = "both", from = From, rate_bp = -25 },
                ["set_repayment"] = new { kind = "set_repayment", account_id = loan, from = From, amount_cents = 300_000 },
                ["interest_only"] = new { kind = "interest_only", account_id = loan, from = From, until = "2028-02-01" },
                ["pay_principal_too"] = new { kind = "pay_principal_too", account_id = loan, from = From },
                ["refinance"] = new { kind = "refinance", account_id = loan, from = From, rate_bp = 500, until = "2047-02-01", costs_cents = 100_000, from_account_id = everyday },
                ["buy_car"] = new { kind = "buy_car", name = "Car", from = From, price_cents = 3_000_000, deposit_cents = 500_000, from_account_id = everyday, account_id = everyday, rate_bp = 800, months = 60, how_often = "monthly", growth_bp = -1_500, owners },
                ["buy_home"] = new { kind = "buy_home", name = "Flat", from = From, price_cents = 60_000_000, deposit_cents = 100_000, costs_cents = 100_000, from_account_id = everyday, account_id = everyday, rate_bp = 600, months = 360, growth_bp = 300, owners },
                ["buy_investment_property"] = new { kind = "buy_investment_property", name = "Unit", from = From, price_cents = 60_000_000, from_account_id = everyday, account_id = everyday, rate_bp = 600, months = 360, growth_bp = 300, weekly_rent_cents = 60_000, owners },
                ["set_inflation"] = new { kind = "set_inflation", rate_bp = 400 },
                ["set_property_growth"] = new { kind = "set_property_growth", rate_bp = 400 },
                ["set_shares_growth"] = new { kind = "set_shares_growth", rate_bp = 400 },
                ["set_super_growth"] = new { kind = "set_super_growth", rate_bp = 400 },
                ["set_vehicle_growth"] = new { kind = "set_vehicle_growth", rate_bp = -400 },
            };
        }
    }

    public static async Task<(bool Refused, string Text)> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);
        return (result.IsError == true, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    private async Task FillAsync()
    {
        var spending = await Home.AddCategoryAsync();
        var income = await Home.AddCategoryAsync(CategoryKind.Income);
        var everyday = Home.NewAccount(opening: 1_000_000);
        (everyday.Name, everyday.Institution, everyday.LastFour) = ("Everyday", "ZQBANK", "7391");
        Everyday = await Home.AddAsync(everyday);
        var loan = Home.NewJointAccount(AccountKind.Mortgage, -40_000_000);
        (loan.Name, loan.Institution, loan.Source) = ("Home loan", "ZQBANK", BalanceSource.Transactions);
        Loan = await Home.AddAsync(loan);
        var super = Home.NewAccount(AccountKind.Super);
        (super.Name, super.Source) = ("Super", BalanceSource.Values);
        var fund = await Home.AddAsync(super);
        Super = fund;
        await Home.RecordAsync(fund, Day(2026, 6, 30), 9_000_000);
        // Taxed income of every other sort: interest, dividends, and a rental.
        var savings = Home.NewAccount(AccountKind.Savings, 5_000_000);
        savings.Name = "Rainy day";
        await Home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{(await Home.AddAsync(savings)).Id}/terms", new SetAccountTermsRequest { Savings = new() { Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 450 } } } });
        var shares = Home.NewAccount(AccountKind.Shares);
        (shares.Name, shares.Source) = ("Shares", BalanceSource.Values);
        var held = await Home.AddAsync(shares);
        await Home.RecordAsync(held, Day(2026, 6, 30), 3_000_000);
        await Home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{held.Id}/terms", new SetAccountTermsRequest { Growth = new() { IncomeYieldBp = 400, IncomePaidToAccountId = Everyday.Id } });
        var flat = Home.NewAccount(AccountKind.Property);
        (flat.Name, flat.Source) = ("Flat", BalanceSource.Values);
        Flat = await Home.AddAsync(flat);
        await Home.RecordAsync(Flat, Day(2026, 6, 30), 50_000_000);
        await Home.PutAsync<AccountTerms>($"/prospera/v1/accounts/{Loan.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { new RateStep { From = Day(2026, 1, 1), RateBp = 600 } }, TermEnds = Day(2050, 6, 30), RepaymentType = RepaymentType.PrincipalAndInterest,
                RepaymentFrequency = Frequency.Monthly, FirstRepayment = Day(2027, 1, 5), PaidFromAccountId = Everyday.Id,
            },
        });
        Pay = await Home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Alex's pay", Kind = RecurringKind.Income, AccountId = Everyday.Id, PersonId = Home.Alex.Id, CategoryId = income.Id, AmountCents = 360_000, Frequency = Frequency.Fortnightly,
            FirstDue = Day(2026, 12, 4), MatchText = "ZQMATCH PAY",
        });
        await Home.PutAsync<PayDetail>($"/prospera/v1/recurring/{Pay.Id}/pay", new SetPayDetailRequest { GrossYearlyCents = 13_579_100, SacrificePerPayCents = 43_700, SuperAccountId = fund.Id });
        Power = await Home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Power\u202e bill", Kind = RecurringKind.Bill, AccountId = Everyday.Id, CategoryId = spending.Id, AmountCents = -12_000, Frequency = Frequency.Monthly, FirstDue = Day(2026, 12, 10), MatchText = "ZQMATCH POWER",
        });
        Rent = await Home.PostAsync<RecurringItem>("/prospera/v1/recurring", new CreateRecurringItemRequest
        {
            Name = "Rent", Kind = RecurringKind.Income, AccountId = Everyday.Id, CategoryId = income.Id, AmountCents = 200_000, Frequency = Frequency.Monthly, FirstDue = Day(2027, 1, 15), MatchText = "ZQMATCH RENT",
        });
        await Home.PutAsync<RentalDetail>($"/prospera/v1/accounts/{Flat.Id}/rental", new SetRentalDetailRequest { ItemIds = { Rent.Id } });
        await Home.SpendAsync(Everyday, Day(2026, 11, 10), -4_400, "ZQDESCRIPTION November", spending.Id);
        await Home.SpendAsync(Everyday, Day(2026, 12, 20), -8_123, "ZQDESCRIPTION shop", spending.Id);
        await Home.SpendAsync(Everyday, Day(2026, 12, 21), -999, "ZQDESCRIPTION unsorted");
        var budget = (await Home.GetAsync<ListBudgetsResponse>("/prospera/v1/budgets")).Budgets.Single(b => b.PersonId == Home.Alex.Id);
        Groceries = await Home.PostAsync<Envelope>($"/prospera/v1/budgets/{budget.Id}/envelopes", new CreateEnvelopeRequest
        {
            BudgetId = budget.Id, Name = "Groceries", Kind = EnvelopeKind.Spending, WeeklyCents = 20_000, StartWeek = Day(2026, 12, 21), CategoryIds = { spending.Id },
        });
        await Home.PostAsync<EnvelopeMove>($"/prospera/v1/budgets/{budget.Id}/moves", new MoveMoneyRequest { BudgetId = budget.Id, ToEnvelopeId = Groceries.Id, AmountCents = 1_000, Date = Day(2026, 12, 25), Note = "ZQNOTE move" });
        await Home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "Holiday", AccountId = Everyday.Id, TargetCents = 1_500_000, TargetDate = Day(2027, 12, 31) });
        await Home.PostAsync<Goal>("/prospera/v1/goals", new CreateGoalRequest { Name = "More super", AccountId = fund.Id, TargetCents = 12_000_000, TargetDate = Day(2029, 12, 31) });
        Rates = await AddAsync("Rates rise", new() { ShiftRates = new() { Scope = RateScope.VariableLoans, From = Day(2027, 2, 1), DeltaBp = 100 } });
        Raise = await AddAsync("A raise", new() { ChangePay = new() { PayId = Pay.Id, From = Day(2027, 2, 1), PercentBp = 10_100 } });

        Unit = await AddAsync("A unit", new()
        {
            BuyProperty = new()
            {
                Name = "Unit", On = Day(2027, 2, 1), PriceCents = 60_000_000, DepositFromAccountId = Everyday.Id, PaidFromAccountId = Everyday.Id, RateBp = 600, Years = 30, RepaymentType = RepaymentType.PrincipalAndInterest,
                GrowthBp = 300, Investment = true, WeeklyRentCents = 60_000, Owners = { new AccountOwner { PersonId = Home.Alex.Id, BasisPoints = 10_000 } },
            },
        });

        async Task<Scenario> AddAsync(string name, ScenarioChange change)
        {
            var scenario = await Home.PostAsync<Scenario>("/prospera/v1/scenarios", new CreateScenarioRequest { Name = name, Note = "ZQNOTE scenario" });
            return await Home.PostAsync<Scenario>($"/prospera/v1/scenarios/{scenario.Id}/changes", new AddChangeRequest { Change = change });
        }
    }
}
